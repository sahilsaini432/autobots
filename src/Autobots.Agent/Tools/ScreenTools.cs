using Autobots.Agent.Computers;
using Newtonsoft.Json.Linq;

namespace Autobots.Agent.Tools;

/// <summary>
/// Base of the tools that act on the screen of a bot. They are off when the provider has no screens.
/// The screen starts on first use: <see cref="IScreenProvider.EnsureScreenAsync"/> makes it or refreshes it.
/// </summary>
public abstract class ScreenTool(SandboxHost host) : ComputerTool(host)
{
    public override bool IsAvailable => Host.HasScreens;

    protected static IScreenProvider ScreensOf(OpenComputer computer) =>
        computer.Provider as IScreenProvider
            ?? throw new ToolInputException($"The {computer.Provider.Id} computer of this bot has no screen.");

    protected static Task<BotScreen> ScreenOfAsync(IScreenProvider screens, OpenComputer computer, ToolContext context, CancellationToken cancellationToken) =>
        screens.EnsureScreenAsync(computer.Handle, context.BotId, cancellationToken);

    protected static int RequiredInt(JObject arguments, string name)
    {
        if (arguments[name] is not { } value || value.Type is not (JTokenType.Integer or JTokenType.Float) || (int?)value is not { } number)
        {
            throw new ToolInputException($"The argument {name} must be a number.");
        }

        return number;
    }
}

/// <summary>Takes a screenshot of the screen of the bot. The image goes back to the model with the text.</summary>
public sealed class ScreenshotTool(SandboxHost host) : ScreenTool(host)
{
    public override ToolDefinition Definition => ScreenshotDefinition.Value;

    protected override async Task<ToolOutput> RunAsync(JObject arguments, OpenComputer computer, ToolContext context, CancellationToken cancellationToken)
    {
        var screens = ScreensOf(computer);
        var screen = await ScreenOfAsync(screens, computer, context, cancellationToken);
        var shot = await screens.ScreenshotAsync(computer.Handle, screen.ScreenId, cancellationToken);
        return new ToolOutput($"The screen is {shot.Width}x{shot.Height}.", [shot.Image]);
    }
}

/// <summary>Clicks at a point on the screen of the bot.</summary>
public sealed class ClickTool(SandboxHost host) : ScreenTool(host)
{
    public override ToolDefinition Definition => ClickDefinition.Value;

    protected override async Task<ToolOutput> RunAsync(JObject arguments, OpenComputer computer, ToolContext context, CancellationToken cancellationToken)
    {
        var x = RequiredInt(arguments, "x");
        var y = RequiredInt(arguments, "y");
        var button = ((string?)arguments["button"]) ?? "left";
        if (button is not ("left" or "right"))
        {
            throw new ToolInputException("The argument button must be left or right.");
        }

        var screens = ScreensOf(computer);
        var screen = await ScreenOfAsync(screens, computer, context, cancellationToken);
        await screens.ActAsync(computer.Handle, screen.ScreenId, new ScreenInput("click", X: x, Y: y, Button: button), cancellationToken);
        return "Clicked. Take a screenshot to see the result.";
    }
}

/// <summary>Types text into the focused window of the computer of the bot.</summary>
public sealed class TypeTool(SandboxHost host) : ScreenTool(host)
{
    public override ToolDefinition Definition => TypeDefinition.Value;

    protected override async Task<ToolOutput> RunAsync(JObject arguments, OpenComputer computer, ToolContext context, CancellationToken cancellationToken)
    {
        var text = Required(arguments, "text");
        var screens = ScreensOf(computer);
        var screen = await ScreenOfAsync(screens, computer, context, cancellationToken);
        await screens.ActAsync(computer.Handle, screen.ScreenId, new ScreenInput("type", Text: text), cancellationToken);
        return "Typed. Take a screenshot to see the result.";
    }
}

/// <summary>Scrolls the screen of the bot.</summary>
public sealed class ScrollTool(SandboxHost host) : ScreenTool(host)
{
    public const int DefaultAmount = 5;

    private static readonly string[] Directions = ["up", "down", "left", "right"];

    public override ToolDefinition Definition => ScrollDefinition.Value;

    protected override async Task<ToolOutput> RunAsync(JObject arguments, OpenComputer computer, ToolContext context, CancellationToken cancellationToken)
    {
        var direction = Required(arguments, "direction");
        if (!Directions.Contains(direction, StringComparer.Ordinal))
        {
            throw new ToolInputException("The argument direction must be up, down, left or right.");
        }

        var amount = Math.Clamp((int?)arguments["amount"] ?? DefaultAmount, 1, 20);
        var screens = ScreensOf(computer);
        var screen = await ScreenOfAsync(screens, computer, context, cancellationToken);
        await screens.ActAsync(computer.Handle, screen.ScreenId, new ScreenInput("scroll", Direction: direction, Amount: amount), cancellationToken);
        return "Scrolled. Take a screenshot to see the result.";
    }
}
