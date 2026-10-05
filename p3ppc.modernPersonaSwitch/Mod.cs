using p3ppc.modernPersonaSwitch.Configuration;
using p3ppc.modernPersonaSwitch.Template;
using Reloaded.Mod.Interfaces;

namespace p3ppc.modernPersonaSwitch;

public sealed class Mod : ModBase
{
    private readonly PersonaSwitchController? _controller;

    public Mod(ModContext context)
    {
        if (!Utils.Initialise(context.Logger, context.Configuration, context.ModLoader))
        {
            return;
        }

        if (context.Hooks == null)
        {
            Utils.LogError("Reloaded.Hooks is unavailable.");
            return;
        }

        _controller = new PersonaSwitchController(context.Hooks);
        _controller.Initialise();
    }

    public override void ConfigurationUpdated(Config configuration)
    {
        Utils.UpdateConfiguration(configuration);
    }

#pragma warning disable CS8618
    public Mod() { }
#pragma warning restore CS8618
}
