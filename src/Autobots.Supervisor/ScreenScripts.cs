using System.Text;

namespace Autobots.Supervisor;

/// <summary>
/// The shell scripts the supervisor runs inside a computer for one screen. They are pure functions
/// of the display number and the browser profile, so they are tested on their own. A display is
/// <c>:&lt;number&gt;</c>; the browser profile lives in the workspace, so it survives a screen close.
/// </summary>
public static class ScreenScripts
{
    /// <summary>Starts the display, the window manager and the browser of the profile. Safe to run again.</summary>
    public static string Ensure(int display, string profile)
    {
        var sb = new StringBuilder();
        sb.Append("set -eu\n");
        sb.Append($"PROFILE={Quote(profile)}\n");
        sb.Append("mkdir -p \"$PROFILE\"\n");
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
        // The browser of the bot profile. A browser that already runs keeps its page.
        sb.Append("BROWSER=\"\"\n");
        sb.Append("for b in chromium google-chrome-stable brave-browser; do command -v \"$b\" >/dev/null 2>&1 && { BROWSER=\"$b\"; break; }; done\n");
        sb.Append("[ -n \"$BROWSER\" ] || { echo 'no browser found in the computer image' >&2; exit 1; }\n");
        sb.Append("if ! pgrep -f -- \"user-data-dir=$PROFILE\" >/dev/null 2>&1; then\n");
        sb.Append($"  env DISPLAY=:{display} \"$BROWSER\" --user-data-dir=\"$PROFILE\" --no-first-run --no-default-browser-check about:blank >/tmp/autobots-chromium-{display}.log 2>&1 &\n");
        sb.Append("fi\n");
        sb.Append("for i in $(seq 1 50); do pgrep -f -- \"user-data-dir=$PROFILE\" >/dev/null 2>&1 && break; sleep 0.1; done\n");
        sb.Append("pgrep -f -- \"user-data-dir=$PROFILE\" >/dev/null 2>&1 || { echo 'the browser did not start' >&2; ");
        sb.Append($"tail -c 2000 /tmp/autobots-chromium-{display}.log >&2 || true; exit 1; }}\n");
        return sb.ToString();
    }

    /// <summary>Stops the browser, the window manager and the display of one screen. The profile stays.</summary>
    public static string Teardown(int display, string profile)
    {
        var sb = new StringBuilder();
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

    /// <summary>Brackets the first slash or letter so a <c>pkill -f</c> pattern does not match the script that runs it.</summary>
    public static string Bracketed(string pattern) =>
        pattern.Length > 0 && (pattern[0] == '/' || char.IsLetter(pattern[0]))
            ? "[" + pattern[0] + "]" + pattern[1..]
            : pattern;

    /// <summary>Quotes a value for <c>sh</c>. Single quotes keep the text literal.</summary>
    public static string Quote(string value) => "'" + value.Replace("'", "'\\''") + "'";
}
