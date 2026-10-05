using System.Runtime.InteropServices;

namespace p3ppc.modernPersonaSwitch;

internal static class NativeConstants
{
    internal const int PersonaCount = 12;
    internal const int PersonaRecordSize = 0x34;
    internal const ushort OneMoreFlag = 0x0008;
    internal const ushort PersonaPermission = 0x0400;
    internal const ushort PersonaActionCommandType = 5;
    internal const short MaleProtagonist = 1;
    internal const short FemaleProtagonist = 99;
}

[StructLayout(LayoutKind.Explicit, Size = NativeConstants.PersonaRecordSize)]
internal struct PersonaRecord
{
    [FieldOffset(0x02)] public short PersonaId;
}

[StructLayout(LayoutKind.Explicit)]
internal unsafe struct BattleAction
{
    [FieldOffset(0x1C)] public ushort Flags;
    [FieldOffset(0x38)] public LiveFighter* LiveFighter;
    [FieldOffset(0xAC)] public ushort CommandType;
    [FieldOffset(0xB4)] public short PersonaId;
}

[StructLayout(LayoutKind.Explicit)]
internal struct LiveFighter
{
    [FieldOffset(0xA2)] public byte Side;
    [FieldOffset(0xA4)] public short MemberId;
}

[StructLayout(LayoutKind.Explicit)]
internal struct BattleInfo
{
    [FieldOffset(0xB60)] public nint CurrentAction;
}

[StructLayout(LayoutKind.Explicit)]
internal struct TurnTask
{
    [FieldOffset(0x48)] public nint Args;
}

[StructLayout(LayoutKind.Explicit)]
internal struct TurnArgs
{
    [FieldOffset(0xE8)] public byte BattleInfo;
    [FieldOffset(0x198)] public byte MainMenu;
}
