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
        Assert.Contains("--user-data-dir=\"$PROFILE\"", script);
        Assert.Contains("PROFILE='/home/autobots/.browser-profiles/bot-1'", script);
        // The browser is only started when it is not already running, so a page survives a second ensure.
        Assert.Contains("if ! pgrep -f -- \"user-data-dir=$PROFILE\"", script);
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
}
