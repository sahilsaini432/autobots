using System.Text;

namespace Autobots.Supervisor;

/// <summary>
/// The shell scripts the supervisor runs inside a computer for one screen. They are pure functions
/// of the display number and the browser profile, so they are tested on their own. A display is
/// <c>:&lt;number&gt;</c>; the browser profile lives in the workspace, so it survives a screen close.
/// </summary>
public static class ScreenScripts
{
    /// <summary>Starts the display, the window manager and the browser of the profile through the
    /// image launcher, and waits for a browser window. Safe to run again.</summary>
    public static string Ensure(int display, string profile)
    {
        var sb = new StringBuilder();
        sb.Append("set -eu\n");
        sb.Append($"PROFILE={Quote(profile)}\n");
        sb.Append("mkdir -p \"$PROFILE\" /tmp/autobots\n");
        // The display: Xvfb answers xdpyinfo only when it is up.
        sb.Append($"if ! xdpyinfo -display :{display} >/dev/null 2>&1; then\n");
        sb.Append($"  Xvfb :{display} -screen 0 1280x800x24 -ac +extension RANDR +render -noreset >/tmp/autobots-xvfb-{display}.log 2>&1 &\n");
        sb.Append($"  for i in $(seq 1 100); do xdpyinfo -display :{display} >/dev/null 2>&1 && break; sleep 0.1; done\n");
        sb.Append($"  xdpyinfo -display :{display} >/dev/null 2>&1 || {{ echo 'Xvfb failed to start' >&2; tail -c 2000 /tmp/autobots-xvfb-{display}.log >&2 || true; exit 1; }}\n");
        // The window manager reads the image configuration, as the computer startup does.
        sb.Append($"  mkdir -p /tmp/fluxbox-home-{display}/.fluxbox\n");
        sb.Append($"  cp /etc/autobots/fluxbox/init /tmp/fluxbox-home-{display}/.fluxbox/init 2>/dev/null || true\n");
        sb.Append($"  cp /etc/autobots/fluxbox/apps /tmp/fluxbox-home-{display}/.fluxbox/apps 2>/dev/null || true\n");
        sb.Append($"  cp /etc/autobots/fluxbox/menu /tmp/fluxbox-home-{display}/.fluxbox/menu 2>/dev/null || true\n");
        sb.Append($"  env HOME=/tmp/fluxbox-home-{display} DISPLAY=:{display} fluxbox -rc /tmp/fluxbox-home-{display}/.fluxbox/init >/tmp/autobots-fluxbox-{display}.log 2>&1 &\n");
        sb.Append("fi\n");
        // The browser of the bot profile, started through the image launcher. The launcher
        // removes the NSS wrapper preload that makes Chromium hang. The profile file lets
        // autobots-browser and autobots-focus-or-launch find the bot profile of this display.
        var pattern = Quote(Bracketed($"user-data-dir={profile}"));
        sb.Append($"printf '%s\\n' \"$PROFILE\" >/tmp/autobots/browser-profile-{display}\n");
        sb.Append($"has_window() {{ DISPLAY=:{display} wmctrl -lx 2>/dev/null | grep -qiE 'chromium|google-chrome|brave'; }}\n");
        // A browser that already shows a window keeps its page. A browser process without a
        // window (for example a hung one) is stopped before the new start.
        sb.Append("if ! has_window; then\n");
        sb.Append($"  pkill -f -- {pattern} 2>/dev/null || true\n");
        sb.Append($"  for i in $(seq 1 20); do pgrep -f -- {pattern} >/dev/null 2>&1 || break; sleep 0.1; done\n");
        sb.Append($"  env DISPLAY=:{display} AUTOBOTS_BROWSER_PROFILE=\"$PROFILE\" nohup /usr/local/bin/autobots-browser about:blank </dev/null >/tmp/autobots-chromium-{display}.log 2>&1 &\n");
        // A browser window is the readiness check.
        sb.Append($"  for i in $(seq 1 300); do has_window && break; sleep 0.1; done\n");
        sb.Append($"  has_window || {{ echo 'the browser did not show a window' >&2; tail -c 2000 /tmp/autobots-chromium-{display}.log >&2 || true; exit 1; }}\n");
        sb.Append("fi\n");
        return sb.ToString();
    }

    /// <summary>
    /// Starts the screen viewer of one display: a read-only VNC server on a Unix socket and its
    /// mapping in the token file of the gateway, then the gateway itself. Safe to run again.
    /// </summary>
    public static string ViewTransport(int display, string viewToken)
    {
        var socket = $"{Sockets}/view-{display}-{viewToken}";
        var sb = new StringBuilder();
        sb.Append("set -eu\n");
        sb.Append($"mkdir -p {Targets} {Sockets}\n");
        // The viewer takes no keys: -repeat leaves X key autorepeat to the control process. A
        // viewer that runs without the flag is replaced, so the mapping never turns autorepeat on.
        sb.Append($"if [ ! -S {socket} ] || ! pgrep -f {Quote(ViewPattern(socket))} >/dev/null 2>&1; then\n");
        sb.Append(StopVnc("view", display));
        sb.Append($"  nohup x11vnc -display :{display} -forever -shared -viewonly -repeat -nopw -rfbport 0 -unixsock {socket} -xkb -ncache 0 >/tmp/autobots/x11vnc-view-{display}.log 2>&1 &\n");
        sb.Append("fi\n");
        sb.Append($"for i in $(seq 1 50); do [ -S {socket} ] && break; sleep 0.1; done\n");
        sb.Append($"[ -S {socket} ] || {{ echo 'screen viewer did not start' >&2; tail -c 2000 /tmp/autobots/x11vnc-view-{display}.log >&2 || true; exit 1; }}\n");
        sb.Append(TargetFile(display, "view", $"{viewToken}: unix_socket:{socket}"));
        sb.Append(Gateway());
        return sb.ToString();
    }

    /// <summary>
    /// Starts the input-capable VNC server of one display for a control token, maps the token in
    /// the gateway and starts the gateway. A control that already runs with the same token is kept.
    /// </summary>
    public static string ControlTransport(int display, string controlToken)
    {
        var socket = $"{Sockets}/control-{display}-{ControlSocketKey(controlToken)}";
        var tokenFile = $"/tmp/autobots/control-token-{display}";
        var pattern = Quote(SocketPattern(socket));
        var sb = new StringBuilder();
        sb.Append("set -eu\n");
        sb.Append($"if ! {{ [ -f {tokenFile} ] && [ \"$(cat {tokenFile})\" = {Quote(controlToken)} ] && [ -S {socket} ] && pgrep -f {pattern} >/dev/null 2>&1; }}; then\n");
        sb.Append(Revoke("control", display));
        sb.Append(StopVnc("control", display));
        sb.Append(StopTerminal(display));
        sb.Append($"  rm -f {tokenFile}\n");
        sb.Append($"  mkdir -p {Targets} {Sockets}\n");
        // A person is typing here: shorter polling and batching show input sooner.
        sb.Append($"  nohup x11vnc -display :{display} -forever -shared -nopw -rfbport 0 -unixsock {socket} -xkb -ncache 0 -wait 5 -defer 5 >/tmp/autobots/x11vnc-control-{display}.log 2>&1 &\n");
        sb.Append($"  for i in $(seq 1 50); do [ -S {socket} ] && pgrep -f {pattern} >/dev/null 2>&1 && break; sleep 0.1; done\n");
        sb.Append($"  [ -S {socket} ] && pgrep -f {pattern} >/dev/null 2>&1 || {{ echo 'screen control did not start' >&2; tail -c 2000 /tmp/autobots/x11vnc-control-{display}.log >&2 || true; exit 1; }}\n");
        sb.Append($"  printf %s {Quote(controlToken)} >{tokenFile}\n");
        sb.Append("fi\n");
        // Repair a missing or empty mapping even when the process already runs.
        sb.Append(TargetFile(display, "control", $"{controlToken}: unix_socket:{socket}"));
        sb.Append(Gateway());
        return sb.ToString();
    }

    /// <summary>
    /// Stops the control of one display when the token matches, and prints a marker line. Without
    /// a token it stops the control always. It never touches the view.
    /// </summary>
    public static string ReleaseControl(int display, string? controlToken)
    {
        var tokenFile = $"/tmp/autobots/control-token-{display}";
        var stop = Revoke("control", display) + StopVnc("control", display) + StopTerminal(display) + $"rm -f {tokenFile}\n";
        if (controlToken is null)
        {
            return "set -eu\n" + stop;
        }

        return "set -eu\n"
            + $"if [ -f {tokenFile} ] && [ \"$(cat {tokenFile})\" = {Quote(controlToken)} ]; then\n"
            + stop
            + "  printf 'AUTOBOTS_CONTROL_RELEASED\\n'\n"
            + "fi\n";
    }

    /// <summary>Stops the viewer and the control of one display and drops their token mappings. The display stays.</summary>
    public static string StopTransports(int display) =>
        Revoke("view", display)
        + Revoke("control", display)
        + StopVnc("view", display)
        + StopVnc("control", display)
        + StopTerminal(display)
        + $"rm -f /tmp/autobots/control-token-{display}\n";

    /// <summary>
    /// Starts a shell server for the control token and maps the terminal token to it in the
    /// gateway. It exits 75 when the control token is not the one that holds the display, so a
    /// shell never outlives the lease. A server of the same lease is kept: each connection to it is
    /// its own shell. A server of another lease is stopped first.
    /// </summary>
    public static string Terminal(int display, string controlToken, string terminalToken, string cwd, string program)
    {
        var state = $"/tmp/autobots/terminal-{display}";
        var socket = $"{Sockets}/terminal-{display}-{ControlSocketKey(controlToken)}";
        var tokenFile = $"/tmp/autobots/control-token-{display}";
        var pattern = Quote(TerminalPattern(display, socket));
        var line = $"{terminalToken}: unix_socket:{socket}";
        var target = $"{Targets}/terminal-{display}";
        var sb = new StringBuilder();
        sb.Append("set -eu\n");
        sb.Append($"[ -f {tokenFile} ] && [ \"$(cat {tokenFile})\" = {Quote(controlToken)} ] || exit {TerminalRefused}\n");
        sb.Append($"mkdir -p {Targets} {Sockets} {state}\n");
        sb.Append($"if ! {{ [ -S {socket} ] && pgrep -f {pattern} >/dev/null 2>&1; }}; then\n");
        sb.Append(StopTerminal(display));
        sb.Append($"  mkdir -p {Targets} {Sockets} {state}\n");
        sb.Append($"  printf %s {Quote(program)} >{state}/server.py.next\n");
        sb.Append($"  mv {state}/server.py.next {state}/server.py\n");
        sb.Append($"  nohup python3 -I {state}/server.py {socket} {Quote(cwd)} 8>&- 9>&- 10>&- </dev/null >{state}/server.log 2>&1 &\n");
        sb.Append($"  for i in $(seq 1 50); do [ -S {socket} ] && pgrep -f {pattern} >/dev/null 2>&1 && break; sleep 0.1; done\n");
        sb.Append($"  [ -S {socket} ] && pgrep -f {pattern} >/dev/null 2>&1 || {{ echo 'shell server did not start' >&2; tail -c 2000 {state}/server.log >&2 || true; exit 1; }}\n");
        sb.Append("fi\n");
        // The gateway reads the file on every handshake, so the file is replaced and never edited in place.
        sb.Append($"if ! {{ [ -f {target} ] && grep -qxF {Quote(line)} {target}; }}; then\n");
        sb.Append($"  {{ cat {target} 2>/dev/null || true; printf '%s\\n' {Quote(line)}; }} >/tmp/autobots/terminal-target-next-{display}\n");
        sb.Append($"  mv /tmp/autobots/terminal-target-next-{display} {target}\n");
        sb.Append("fi\n");
        sb.Append(Gateway());
        return sb.ToString();
    }

    /// <summary>The exit code of <see cref="Terminal"/> when the control token does not hold the display.</summary>
    public const int TerminalRefused = 75;

    /// <summary>Stops the shell server of one display with its shells, and drops its token mappings.</summary>
    public static string StopTerminal(int display) =>
        Revoke("terminal", display)
        + $"pkill -f {Quote(TerminalStopPattern(display))} 2>/dev/null || true\n"
        + $"rm -rf {Sockets}/terminal-{display}-* /tmp/autobots/terminal-{display}\n";

    private static string TerminalPattern(int display, string socket) =>
        $"^([^ ]*/)?python[0-9.]* +-I +/tmp/autobots/terminal-{display}/server[.]py +{socket}( |$)";

    private static string TerminalStopPattern(int display) =>
        $"^([^ ]*/)?python[0-9.]* +-I +/tmp/autobots/terminal-{display}/server[.]py ";

    /// <summary>The folder of the gateway token files and of the VNC Unix sockets.</summary>
    public const string Targets = "/tmp/autobots/desktop-targets";

    private const string Sockets = "/tmp/autobots/sockets";

    /// <summary>The port the one gateway of a computer listens on, published on the host loopback.</summary>
    public const int GatewayPort = 6080;

    /// <summary>Stops the browser, the window manager and the display of one screen. The profile stays.</summary>
    public static string Teardown(int display, string profile)
    {
        var sb = new StringBuilder();
        // Drop the screen transports first, so a viewer disconnects before the display goes away.
        sb.Append("set -eu\n");
        sb.Append(StopTransports(display));
        // Stop the browser of this screen first, then the window manager and the display.
        // The bracket in a pattern keeps it from matching the script that runs it.
        sb.Append($"pkill -f -- {Quote(Bracketed($"user-data-dir={profile}"))} 2>/dev/null || true\n");
        sb.Append("sleep 0.2\n");
        sb.Append($"pkill -f -- {Quote(Bracketed($"fluxbox -rc /tmp/fluxbox-home-{display}/.fluxbox/init"))} 2>/dev/null || true\n");
        sb.Append($"pkill -f -- {Quote(Bracketed($"Xvfb :{display} -screen"))} 2>/dev/null || true\n");
        sb.Append($"rm -f /tmp/.X{display}-lock /tmp/.X11-unix/X{display}\n");
        sb.Append($"rm -rf /tmp/fluxbox-home-{display}\n");
        return sb.ToString();
    }

    /// <summary>Captures the screen and prints the size, then the PNG as base64 on one line.</summary>
    public static string Screenshot(int display) =>
        $"set -eu\n"
        + $"env DISPLAY=:{display} import -window root /tmp/autobots-shot-{display}.png\n"
        + $"identify -format \"%w %h\" /tmp/autobots-shot-{display}.png; echo\n"
        + $"base64 -w0 /tmp/autobots-shot-{display}.png; echo\n"
        + $"rm -f /tmp/autobots-shot-{display}.png\n";

    /// <summary>Builds the xdotool command of one input action. Throws <see cref="ScreenRequestException"/> on a bad action.</summary>
    public static string Action(int display, ScreenActionRequest action)
    {
        var env = $"env DISPLAY=:{display} ";
        switch (action.Kind)
        {
            case "click":
                if (action.X is not { } x || action.Y is not { } y)
                {
                    throw new ScreenRequestException("A click needs x and y.");
                }

                var button = action.Button == "right" ? "3" : "1";
                return $"{env}xdotool mousemove -- {x} {y} click {button}\n";
            case "type":
                if (string.IsNullOrEmpty(action.Text))
                {
                    throw new ScreenRequestException("A type action needs text.");
                }

                return $"{env}xdotool type --clearmodifiers -- {Quote(action.Text)}\n";
            case "key":
                if (string.IsNullOrEmpty(action.Key))
                {
                    throw new ScreenRequestException("A key action needs key.");
                }

                return $"{env}xdotool key --clearmodifiers {Quote(MapKey(action.Key))}\n";
            case "scroll":
                var direction = Array.IndexOf(ScrollDirections, action.Direction ?? "down");
                if (direction < 0)
                {
                    throw new ScreenRequestException("A scroll action needs direction up, down, left or right.");
                }

                var amount = Math.Clamp(action.Amount ?? 3, 1, 20);
                return $"{env}xdotool click --repeat {amount} {ScrollButtons[direction]}\n";
            default:
                throw new ScreenRequestException($"The action {action.Kind} is not known. Use click, type, scroll or key.");
        }
    }

    private static readonly string[] ScrollButtons = ["4", "5", "6", "7"]; // up, down, left, right
    private static readonly string[] ScrollDirections = ["up", "down", "left", "right"];

    /// <summary>The xdotool name of a key, as the TypeScript supervisor maps it.</summary>
    public static string MapKey(string key) => key.ToLowerInvariant() switch
    {
        "enter" or "return" => "Return",
        "esc" or "escape" => "Escape",
        "space" => "space",
        "tab" => "Tab",
        "backspace" => "BackSpace",
        "ctrl" or "control" => "ctrl",
        "alt" => "alt",
        "shift" => "shift",
        "meta" or "cmd" or "super" => "super",
        _ => key,
    };

    /// <summary>
    /// Starts the one gateway of the computer: websockify serves the noVNC page and carries the
    /// WebSocket to the VNC sockets. The token file maps a capability token to its socket, and the
    /// gateway reloads the folder on every handshake, so a revoked token fails at once.
    /// </summary>
    private static string Gateway()
    {
        var sb = new StringBuilder();
        sb.Append("if command -v websockify >/dev/null 2>&1; then proxy=$(command -v websockify); elif [ -x /opt/noVNC/utils/websockify/run ]; then proxy=/opt/noVNC/utils/websockify/run; else echo 'websockify is required' >&2; exit 1; fi\n");
        sb.Append("if [ -d /usr/share/novnc ]; then web=/usr/share/novnc; elif [ -d /opt/noVNC ]; then web=/opt/noVNC; else echo 'noVNC is required' >&2; exit 1; fi\n");
        sb.Append($"mkdir -p {Targets}\n");
        // This lock only covers gateway startup; the screen startup stays independent.
        sb.Append($"exec 10>/tmp/autobots/gateway-{GatewayPort}.lock; flock -w 120 10\n");
        // The pattern is anchored at the program, so it never matches the script that runs it.
        sb.Append($"if ! pgrep -f {Quote(GatewayPattern())} >/dev/null 2>&1 || ! (echo >/dev/tcp/127.0.0.1/{GatewayPort}) >/dev/null 2>&1; then\n");
        sb.Append($"  nohup \"$proxy\" --heartbeat=30 --web=\"$web\" --token-plugin=TokenFile --token-source={Targets} 0.0.0.0:{GatewayPort} 8>&- 9>&- 10>&- </dev/null >/tmp/autobots/gateway-{GatewayPort}.log 2>&1 &\n");
        sb.Append("fi\n");
        sb.Append($"for i in $(seq 1 50); do (echo >/dev/tcp/127.0.0.1/{GatewayPort}) >/dev/null 2>&1 && break; sleep 0.1; done\n");
        sb.Append("flock -u 10; exec 10>&-\n");
        sb.Append($"(echo >/dev/tcp/127.0.0.1/{GatewayPort}) >/dev/null 2>&1 || {{ echo 'screen gateway did not start' >&2; tail -c 2000 /tmp/autobots/gateway-{GatewayPort}.log >&2 || true; exit 1; }}\n");
        return sb.ToString();
    }

    private static string GatewayPattern() =>
        $"^([^ ]*/)?python[0-9.]* +(-m +websockify|[^ ]*websockify[^ ]*) +.*--token-source={Targets}.*0[.]0[.]0[.]0:{GatewayPort}( |$)";

    /// <summary>Writes the token mapping of one display, and only when it changes. Replacing an
    /// unchanged mapping on every call races the gateway, which reloads the folder per handshake.</summary>
    private static string TargetFile(int display, string kind, string desired) =>
        $"desired={Quote(desired)}\n"
        + $"if [ ! -f {Targets}/{kind}-{display} ] || [ \"$(cat {Targets}/{kind}-{display})\" != \"$desired\" ]; then\n"
        + $"  printf '%s\\n' \"$desired\" >/tmp/autobots/{kind}-target-next-{display}\n"
        + $"  mv /tmp/autobots/{kind}-target-next-{display} {Targets}/{kind}-{display}\n"
        + "fi\n";

    /// <summary>Drops the token mapping of one display: an empty file maps no token, so the next
    /// handshake fails and the running viewers end with their VNC process.</summary>
    private static string Revoke(string kind, int display) =>
        $": >/tmp/autobots/{kind}-target-next-{display}\n"
        + $"mv /tmp/autobots/{kind}-target-next-{display} {Targets}/{kind}-{display}\n";

    private static string StopVnc(string kind, int display)
    {
        // The pattern ends at the display, so it stops every socket of this display and kind.
        var pattern = Quote($"^([^ ]*/)?x11vnc .* -unixsock {Sockets}/{kind}-{display}-");
        return $"pkill -f {pattern} 2>/dev/null || true\n"
            + $"for i in $(seq 1 10); do pgrep -f {pattern} >/dev/null 2>&1 || break; sleep 0.1; done\n"
            + $"pkill -KILL -f {pattern} 2>/dev/null || true\n";
    }

    /// <summary>The process pattern of one VNC socket. It is anchored at the program, so it never
    /// matches the script that runs it.</summary>
    private static string SocketPattern(string socket) => $"^([^ ]*/)?x11vnc .* -unixsock {socket}( |$)";

    private static string ViewPattern(string socket) => $"^([^ ]*/)?x11vnc .* -viewonly -repeat .* -unixsock {socket}( |$)";

    /// <summary>The socket key of a control token: a hash of it, as the TypeScript supervisor uses.</summary>
    public static string ControlSocketKey(string controlToken) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(controlToken)))[..32].ToLowerInvariant();

    /// <summary>Brackets the first slash or letter so a <c>pkill -f</c> pattern does not match the script that runs it.</summary>
    public static string Bracketed(string pattern) =>
        pattern.Length > 0 && (pattern[0] == '/' || char.IsLetter(pattern[0]))
            ? "[" + pattern[0] + "]" + pattern[1..]
            : pattern;

    /// <summary>Quotes a value for <c>sh</c>. Single quotes keep the text literal.</summary>
    public static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";
}
