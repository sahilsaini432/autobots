using Autobots.Supervisor;

namespace Autobots.Supervisor.Tests;

public class ScreenScriptsTests
{
    [Fact]
    public void Ensure_starts_the_display_the_window_manager_and_the_browser_of_the_profile()
    {
        var script = ScreenScripts.Ensure(2, "/home/autobots/.browser-profiles/bot-1");

        Assert.Contains("Xvfb :2 -screen 0 1280x800x24", script);
        Assert.Contains("fluxbox -rc /tmp/fluxbox-home-2/.fluxbox/init", script);
        Assert.Contains("PROFILE='/home/autobots/.browser-profiles/bot-1'", script);
        // The browser starts only when no browser window shows, so a page survives a second ensure.
        Assert.Contains("printf '%s\\n' \"$PROFILE\" >/tmp/autobots/browser-profile-2", script);
        Assert.Contains("env DISPLAY=:2 AUTOBOTS_BROWSER_PROFILE=\"$PROFILE\" nohup /usr/local/bin/autobots-browser about:blank", script);
        Assert.Contains("DISPLAY=:2 wmctrl -lx", script);
        Assert.Contains("pkill -f -- '[u]ser-data-dir=/home/autobots/.browser-profiles/bot-1'", script);
        Assert.DoesNotContain("for b in chromium", script);
    }

    [Fact]
    public void Teardown_stops_only_the_processes_of_one_screen()
    {
        var script = ScreenScripts.Teardown(2, "/home/autobots/.browser-profiles/bot-1");

        // The bracket keeps the pattern from matching the script that runs it.
        Assert.Contains("pkill -f -- '[u]ser-data-dir=/home/autobots/.browser-profiles/bot-1'", script);
        Assert.Contains("pkill -f -- '[f]luxbox -rc /tmp/fluxbox-home-2/.fluxbox/init'", script);
        Assert.Contains("pkill -f -- '[X]vfb :2 -screen'", script);
        Assert.Contains("rm -f /tmp/.X2-lock /tmp/.X11-unix/X2", script);
        // The browser profile stays in the workspace.
        Assert.DoesNotContain("rm -rf /home/autobots", script);
    }

    [Fact]
    public void Screenshot_prints_the_size_then_the_png()
    {
        var script = ScreenScripts.Screenshot(3);

        Assert.Contains("env DISPLAY=:3 import -window root", script);
        Assert.Contains("identify -format \"%w %h\"", script);
        Assert.Contains("base64 -w0", script);
    }

    [Fact]
    public void Action_click_moves_and_clicks_the_right_button()
    {
        var left = ScreenScripts.Action(2, new ScreenActionRequest("click", X: 10, Y: 20, Button: "left"));
        Assert.Equal("env DISPLAY=:2 xdotool mousemove -- 10 20 click 1\n", left);

        var right = ScreenScripts.Action(2, new ScreenActionRequest("click", X: 1, Y: 2, Button: "right"));
        Assert.Contains("click 3", right);
    }

    [Fact]
    public void Action_types_and_presses_keys()
    {
        Assert.Contains("xdotool type --clearmodifiers -- 'hello world'", ScreenScripts.Action(2, new ScreenActionRequest("type", Text: "hello world")));
        Assert.Contains("xdotool key --clearmodifiers 'Return'", ScreenScripts.Action(2, new ScreenActionRequest("key", Key: "enter")));
    }

    [Fact]
    public void Action_scrolls_with_the_wheel_button_of_the_direction()
    {
        Assert.Contains("xdotool click --repeat 3 4", ScreenScripts.Action(2, new ScreenActionRequest("scroll", Direction: "up")));
        Assert.Contains("xdotool click --repeat 5 5", ScreenScripts.Action(2, new ScreenActionRequest("scroll", Direction: "down", Amount: 5)));
    }

    [Theory]
    [InlineData("click")]                                  // no x and y
    [InlineData("type")]                                   // no text
    [InlineData("key")]                                    // no key
    [InlineData("scroll-left")]                            // unknown kind
    public void Action_refuses_an_incomplete_request(string kind)
    {
        Assert.Throws<ScreenRequestException>(() => ScreenScripts.Action(2, new ScreenActionRequest(kind)));
    }

    [Theory]
    [InlineData("enter", "Return")]
    [InlineData("ESC", "Escape")]
    [InlineData("space", "space")]
    [InlineData("CTRL", "ctrl")]
    [InlineData("f1", "f1")]
    public void MapKey_uses_the_xdotool_name(string key, string expected)
    {
        Assert.Equal(expected, ScreenScripts.MapKey(key));
    }

    [Fact]
    public void Bracketed_brackets_the_first_letter_but_keeps_other_starts()
    {
        Assert.Equal("[u]ser", ScreenScripts.Bracketed("user"));
        Assert.Equal("[/]usr", ScreenScripts.Bracketed("/usr"));
        Assert.Equal("'quote", ScreenScripts.Bracketed("'quote"));
    }

    [Fact]
    public void Quote_keeps_the_text_literal()
    {
        Assert.Equal("'plain'", ScreenScripts.Quote("plain"));
        Assert.Equal("'it'\\''s'", ScreenScripts.Quote("it's"));
    }

    [Fact]
    public void ViewTransport_starts_a_read_only_vnc_and_maps_the_token()
    {
        var script = ScreenScripts.ViewTransport(2, "view-token-1");

        // The viewer takes no keys: -repeat leaves X key autorepeat to the control process.
        Assert.Contains("x11vnc -display :2 -forever -shared -viewonly -repeat -nopw -rfbport 0 -unixsock /tmp/autobots/sockets/view-2-view-token-1 -xkb -ncache 0", script);
        // The mapping goes to the token file of the gateway, and only when it changes.
        Assert.Contains("view-token-1: unix_socket:/tmp/autobots/sockets/view-2-view-token-1", script);
        Assert.Contains("mv /tmp/autobots/view-target-next-2 /tmp/autobots/desktop-targets/view-2", script);
        // The pattern is anchored, so pkill never matches the script that runs it.
        Assert.Contains("^([^ ]*/)?x11vnc .* -viewonly -repeat", script);
        Assert.StartsWith("set -eu", script);
    }

    [Fact]
    public void ControlTransport_starts_an_input_capable_vnc_and_keeps_a_matching_control()
    {
        var script = ScreenScripts.ControlTransport(2, "lease-token-1");
        var socket = $"/tmp/autobots/sockets/control-2-{ScreenScripts.ControlSocketKey("lease-token-1")}";

        // No -viewonly: a person types here. Shorter polling shows input sooner.
        Assert.Contains($"x11vnc -display :2 -forever -shared -nopw -rfbport 0 -unixsock {socket} -xkb -ncache 0 -wait 5 -defer 5", script);
        // The token file names the lease, so a give back with the wrong token stops nothing.
        Assert.Contains("if ! { [ -f /tmp/autobots/control-token-2 ] && [ \"$(cat /tmp/autobots/control-token-2)\" = 'lease-token-1' ]", script);
        Assert.Contains("printf %s 'lease-token-1' >/tmp/autobots/control-token-2", script);
        Assert.Contains($"lease-token-1: unix_socket:{socket}", script);
    }

    [Fact]
    public void Terminal_exits_75_unless_the_control_token_holds_the_display_and_maps_the_terminal_token()
    {
        var script = ScreenScripts.Terminal(2, "lease-1", "term-1", "/home/autobots/workspace", "print('x')\n");
        var socket = $"/tmp/autobots/sockets/terminal-2-{ScreenScripts.ControlSocketKey("lease-1")}";

        Assert.Contains("[ \"$(cat /tmp/autobots/control-token-2)\" = 'lease-1' ] || exit 75", script);
        Assert.Contains($"python3 -I /tmp/autobots/terminal-2/server.py {socket} '/home/autobots/workspace'", script);
        Assert.Contains($"term-1: unix_socket:{socket}", script);
        // The program travels as text and the file is replaced, never edited in place.
        Assert.Contains("printf %s 'print('\\''x'\\'')\n' >/tmp/autobots/terminal-2/server.py.next", script);
    }

    [Fact]
    public void The_end_of_a_control_stops_its_shells()
    {
        var stop = ScreenScripts.StopTerminal(2);
        Assert.Contains("pkill -f", stop);
        Assert.Contains("mv /tmp/autobots/terminal-target-next-2 /tmp/autobots/desktop-targets/terminal-2", stop);

        Assert.Contains(stop, ScreenScripts.ReleaseControl(2, "lease-1"));
        Assert.Contains(stop, ScreenScripts.ReleaseControl(2, null));
        Assert.Contains(stop, ScreenScripts.StopTransports(2));
        Assert.Contains(stop, ScreenScripts.ControlTransport(2, "lease-2"));
    }

    [Fact]
    public void ControlSocketKey_is_a_stable_hash_of_the_token()
    {
        Assert.Equal(32, ScreenScripts.ControlSocketKey("lease-1").Length);
        Assert.Equal(ScreenScripts.ControlSocketKey("lease-1"), ScreenScripts.ControlSocketKey("lease-1"));
        Assert.NotEqual(ScreenScripts.ControlSocketKey("lease-1"), ScreenScripts.ControlSocketKey("lease-2"));
    }

    [Fact]
    public void ReleaseControl_stops_only_a_matching_control_and_prints_the_marker()
    {
        var matched = ScreenScripts.ReleaseControl(2, "lease-1");
        Assert.Contains("if [ -f /tmp/autobots/control-token-2 ] && [ \"$(cat /tmp/autobots/control-token-2)\" = 'lease-1' ]", matched);
        Assert.Contains("AUTOBOTS_CONTROL_RELEASED", matched);
        // The view mapping stays: giving back control leaves the viewer open.
        Assert.DoesNotContain("desktop-targets/view-2", matched);

        var withoutToken = ScreenScripts.ReleaseControl(2, null);
        Assert.DoesNotContain("if [ -f", withoutToken);
        Assert.DoesNotContain("AUTOBOTS_CONTROL_RELEASED", withoutToken);
    }

    [Fact]
    public void StopTransports_drops_both_mappings_and_stops_both_vnc_processes()
    {
        var script = ScreenScripts.StopTransports(2);

        // Revocation empties the token file, so the next handshake fails.
        Assert.Contains(": >/tmp/autobots/view-target-next-2", script);
        Assert.Contains("mv /tmp/autobots/view-target-next-2 /tmp/autobots/desktop-targets/view-2", script);
        Assert.Contains(": >/tmp/autobots/control-target-next-2", script);
        Assert.Contains("pkill -f '^([^ ]*/)?x11vnc .* -unixsock /tmp/autobots/sockets/view-2-'", script);
        Assert.Contains("pkill -f '^([^ ]*/)?x11vnc .* -unixsock /tmp/autobots/sockets/control-2-'", script);
        Assert.Contains("rm -f /tmp/autobots/control-token-2", script);
    }

    [Fact]
    public void Teardown_stops_the_transports_before_the_display()
    {
        var script = ScreenScripts.Teardown(2, "/home/autobots/.browser-profiles/bot-1");

        var transports = script.IndexOf("desktop-targets/view-2", StringComparison.Ordinal);
        var display = script.IndexOf("[X]vfb :2 -screen", StringComparison.Ordinal);
        Assert.True(transports >= 0 && display > transports, "the transports stop before the display");
    }

    [Fact]
    public void Gateway_serves_the_page_and_maps_tokens_to_sockets()
    {
        var script = ScreenScripts.ViewTransport(2, "view-token-1");

        // One gateway per computer, started once under a lock, with the token file plugin.
        Assert.Contains("flock -w 120 10", script);
        Assert.Contains("--token-plugin=TokenFile --token-source=/tmp/autobots/desktop-targets 0.0.0.0:6080", script);
        Assert.Contains("/dev/tcp/127.0.0.1/6080", script);
    }
}
