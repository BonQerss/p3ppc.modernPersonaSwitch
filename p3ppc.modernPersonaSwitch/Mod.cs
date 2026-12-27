using p3ppc.modernPersonaSwitch.Configuration;
using p3ppc.modernPersonaSwitch.Template;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;
using System.Runtime.InteropServices;

namespace p3ppc.modernPersonaSwitch;

public sealed unsafe class Mod : ModBase
{
    private const int MenuPersona = 5;
    private const int ActionFlags = 0x1C;
    private const ushort CanSwitch = 0x400;
    private const ushort ExtraTurn = 0x4;
    private const int PersonaCount = 12;
    private const int PersonaSize = 0x34;

    private IHook<MenuAvailableDelegate>? _availableHook;
    private IHook<SwitchDoneDelegate>? _switchDoneHook;
    private IHook<PersonaRowDelegate>? _rowHook;
    private short* _equippedSlot;
    private byte* _stock;
    private uint* _rowColors;
    private static readonly int[] ColorSlots = { 0x14 / 4, 0x1C / 4, (0x14 + 0x50) / 4, (0x1C + 0x50) / 4 };

    private short _original;
    private bool _turnAllowed;
    private bool _open;
    private bool _lastExtra;
    private string _lastLog = "";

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
        var hooks = context.Hooks;

        Utils.SigScan("0F B7 05 ?? ?? ?? ?? 48 8D 0D ?? ?? ?? ?? BF 04 00 00 00 66 89 83 F8 07 00 00", "Persona storage", address =>
        {
            _equippedSlot = (short*)Utils.GetGlobalAddress((nuint)(address + 3));
            _stock = (byte*)Utils.GetGlobalAddress((nuint)(address + 10));
        });

        Utils.SigScan("48 89 5C 24 08 57 48 83 EC 20 48 8B D9 0F B7 FA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 0F B7 CF E8 ?? ?? ?? ?? 85 C0 0F 84 ?? ?? ?? ?? 0F BF C7 FF C8 83 F8 0D", "BtlMenuAvailable", address =>
        {
            _availableHook = hooks.CreateHook<MenuAvailableDelegate>(MenuAvailable, address).Activate();
        });

        Utils.SigScan("40 53 48 83 EC 20 48 8B D9 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 0B 48 BA FF FF FF FF FF FF FF 3F E8 ?? ?? ?? ?? 48 85 C0 75 ?? 48 8B 43 38 80 B8 A2 00 00 00 00 75 09 B8 FF FB 00 00 66 21 43 1C", "Persona switch finish", address =>
        {
            _switchDoneHook = hooks.CreateHook<SwitchDoneDelegate>(SwitchDone, address).Activate();
        });

        Utils.SigScan("48 8B C4 48 89 58 08 48 89 68 18 48 89 70 20 57 41 54 41 55 41 56 41 57 48 81 EC 90 00 00 00 0F 29 70 C8 48 8B D9 0F 29 78 B8 48 8D 0D ?? ?? ?? ?? 44 0F 29 40 A8 0F 28 FB", "Persona list row", address =>
        {
            // Row text colours: highlighted at +0x14, normal at +0x1C, the female protagonist's set 0x50 later
            nint lea = address + 0x6B;
            _rowColors = (uint*)(lea + 7 + *(int*)(lea + 3));
            _rowHook = hooks.CreateHook<PersonaRowDelegate>(PersonaRow, address).Activate();
        });
    }

    // The game greys out the Persona command while the action's 0x400 flag is clear, and clears it when a switch
    // finishes. A turn starts when the flag comes back or when the extra turn flag of a One More appears
    private ulong MenuAvailable(nint action, int menu)
    {
        ulong available = _availableHook!.OriginalFunction(action, menu);
        if ((short)menu != MenuPersona || action == 0 || !IsProtagonist(action) || _stock == null)
        {
            return available;
        }

        ushort flags = *(ushort*)(action + ActionFlags);
        bool granted = (flags & CanSwitch) != 0;
        bool extra = (flags & ExtraTurn) != 0;
        short equipped = Equipped();

        if (granted || (extra && !_lastExtra))
        {
            // One More turns only stay open on the Persona the chain started with
            if (!extra)
            {
                _original = equipped;
                _turnAllowed = true;
            }
            else
            {
                _turnAllowed = equipped == _original;
            }
            _open = !granted && _turnAllowed;
        }
        _lastExtra = extra;
        Log($"flags 0x{flags:X}, equipped {equipped}, started with {_original}, turn open {_turnAllowed}, kept open {_open}.");

        if (granted)
        {
            return _turnAllowed ? available : 0;
        }
        if (!_open)
        {
            return available;
        }

        *(ushort*)(action + ActionFlags) = (ushort)(flags | CanSwitch);
        available = _availableHook.OriginalFunction(action, menu);
        *(ushort*)(action + ActionFlags) = flags;
        return available;
    }

    private nint SwitchDone(nint action)
    {
        ushort before = action != 0 ? *(ushort*)(action + ActionFlags) : (ushort)0;
        nint result = _switchDoneHook!.OriginalFunction(action);
        if (action != 0 && (before & CanSwitch) != 0 && (*(ushort*)(action + ActionFlags) & CanSwitch) == 0 && IsProtagonist(action))
        {
            _open = _turnAllowed;
            Log($"Switched to {Equipped()}, started the turn with {_original}.");
        }
        return result;
    }

    private nint PersonaRow(nint battle, int slot, float x, float y, byte alpha, int highlighted)
    {
        short original = _original;
        if (_rowColors == null || original <= 0 || original == Equipped() || PersonaId(slot) != original)
        {
            return _rowHook!.OriginalFunction(battle, slot, x, y, alpha, highlighted);
        }

        // The row draws its text from the shared colour table, so the Persona the turn started with borrows blue
        // for this one row. Colours are stored as A B G R
        uint* entries = stackalloc uint[4];
        VirtualProtect((nint)_rowColors, 0x80, 0x04, out uint old);
        for (int i = 0; i < 4; i++)
        {
            entries[i] = _rowColors[ColorSlots[i]];
            _rowColors[ColorSlots[i]] = i % 2 == 0 ? 0xFFFFD89Cu : 0xFFFF9C30u;
        }
        try
        {
            return _rowHook!.OriginalFunction(battle, slot, x, y, alpha, highlighted);
        }
        finally
        {
            for (int i = 0; i < 4; i++)
            {
                _rowColors[ColorSlots[i]] = entries[i];
            }
            VirtualProtect((nint)_rowColors, 0x80, old, out _);
        }
    }

    private static bool IsProtagonist(nint action)
    {
        nint fighter = *(nint*)(action + 0x38);
        return fighter != 0 && *(byte*)(fighter + 0xA2) == 0 && *(short*)(fighter + 0xA4) == 1;
    }

    private short Equipped()
    {
        int slot = _equippedSlot != null ? *_equippedSlot : -1;
        return (uint)slot < PersonaCount ? PersonaId(slot) : (short)0;
    }

    private short PersonaId(int slot)
    {
        if (_stock == null || (uint)slot >= PersonaCount || (*(_stock + slot * PersonaSize) & 1) == 0)
        {
            return 0;
        }
        return *(short*)(_stock + slot * PersonaSize + 2);
    }

    // The menu asks every frame, so only changes get logged
    private void Log(string message)
    {
        if (message != _lastLog)
        {
            _lastLog = message;
            Utils.LogDebug(message);
        }
    }

    public override void ConfigurationUpdated(Config configuration)
    {
        Utils.UpdateConfiguration(configuration);
    }

    [DllImport("kernel32.dll")]
    private static extern bool VirtualProtect(nint address, nuint size, uint protection, out uint oldProtection);

    [Function(CallingConventions.Microsoft)] private delegate ulong MenuAvailableDelegate(nint action, int menu);
    [Function(CallingConventions.Microsoft)] private delegate nint SwitchDoneDelegate(nint action);
    [Function(CallingConventions.Microsoft)] private delegate nint PersonaRowDelegate(nint battle, int slot, float x, float y, byte alpha, int highlighted);

#pragma warning disable CS8618
    public Mod() { }
#pragma warning restore CS8618
}
