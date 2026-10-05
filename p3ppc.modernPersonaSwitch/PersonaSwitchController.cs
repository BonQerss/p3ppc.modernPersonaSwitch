using p3ppc.modernPersonaSwitch.Configuration;
using Reloaded.Hooks.Definitions;
using Reloaded.Hooks.Definitions.X64;
using IReloadedHooks = Reloaded.Hooks.ReloadedII.Interfaces.IReloadedHooks;
using System.Threading;

namespace p3ppc.modernPersonaSwitch;

internal unsafe sealed class PersonaSwitchController
{
    private readonly IReloadedHooks _hooks;
    private IHook<OneMoreCheckDelegate>? _oneMoreCheckHook;
    private IHook<TurnInitDelegate>? _turnInitHook;
    private IHook<BattleMenuInputDelegate>? _menuInputHook;
    private IHook<BattlePersonaMenuDelegate>? _personaMenuHook;
    private nint _equippedPersonaSlot;
    private PersonaRecord* _personaStock;
    private BattleAction* _pendingOneMoreAction;
    private BattleAction* _currentAction;
    private nint _mainMenu;
    private bool _hasSwitchedThisActorTurn;
    private bool _phaseAllowsSwitch;
    private short _originalPersonaId = -1;
    private short _lastConfirmedPersonaId = -1;
    private int _resolvedTargets;

    internal bool IsInitialized => Volatile.Read(ref _resolvedTargets) == 5;

    internal PersonaSwitchController(IReloadedHooks hooks) => _hooks = hooks;

    internal void Initialise()
    {
        Utils.SigScan("0F B7 05 ?? ?? ?? ?? 48 8D 0D ?? ?? ?? ?? BF 04 00 00 00 66 89 83 F8 07 00 00", "Persona storage", address =>
        {
            _equippedPersonaSlot = (nint)Utils.GetGlobalAddress((nuint)(address + 3));
            _personaStock = (PersonaRecord*)Utils.GetGlobalAddress((nuint)(address + 10));
            MarkResolved();
        });

        Utils.SigScan("48 89 5C 24 ?? 57 48 83 EC 20 48 89 CF 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 8B 47 ??", "One More check", address =>
        {
            _oneMoreCheckHook = _hooks.CreateHook<OneMoreCheckDelegate>(OnOneMoreCheck, address).Activate();
            MarkResolved();
        });

        Utils.SigScan("48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 57 48 83 EC 60 48 8B 05 ?? ?? ?? ?? 48 31 E0 48 89 44 24 ?? 48 89 CB", "Battle turn init", address =>
        {
            _turnInitHook = _hooks.CreateHook<TurnInitDelegate>(OnTurnInit, address).Activate();
            MarkResolved();
        });

        Utils.SigScan("40 53 57 48 83 EC 48 48 8B D9 8B FA 48 8D 0D ?? ?? ?? ?? E8 ?? ?? ?? ?? 44 0F B7 53 08 45 33 C9", "Battle menu input", address =>
        {
            _menuInputHook = _hooks.CreateHook<BattleMenuInputDelegate>(OnBattleMenuInput, address).Activate();
            MarkResolved();
        });

        Utils.SigScan("48 89 5C 24 18 55 56 57 48 83 EC 40 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 44 24 30 48 8B F1 48 8B DA", "Battle Persona menu", address =>
        {
            _personaMenuHook = _hooks.CreateHook<BattlePersonaMenuDelegate>(OnBattlePersonaMenu, address).Activate();
            MarkResolved();
        });
    }

    private void MarkResolved()
    {
        if (Interlocked.Increment(ref _resolvedTargets) == 5)
        {
            Utils.Log("Persona switching is ready and keeps the One More lock.");
        }
    }

    private uint OnOneMoreCheck(nint actionAddress)
    {
        uint result = _oneMoreCheckHook!.OriginalFunction(actionAddress);
        BattleAction* action = (BattleAction*)actionAddress;
        if (result != 0 && IsProtagonistAction(action))
        {
            _pendingOneMoreAction = action;
        }
        return result;
    }

    private void OnTurnInit(nint taskAddress, nint actionAddress)
    {
        BattleAction* action = (BattleAction*)actionAddress;
        bool isOneMore = action != null && (action == _pendingOneMoreAction || (action->Flags & NativeConstants.OneMoreFlag) != 0);

        _turnInitHook!.OriginalFunction(taskAddress, actionAddress);
        _pendingOneMoreAction = null;
        _currentAction = action;

        TurnTask* task = (TurnTask*)taskAddress;
        TurnArgs* args = task != null && task->Args != 0 ? (TurnArgs*)task->Args : null;
        _mainMenu = args != null ? (nint)(&args->MainMenu) : 0;

        if (!IsProtagonistAction(action))
        {
            _phaseAllowsSwitch = false;
            return;
        }

        bool nativePermission = HasPersonaPermission();
        short equippedPersonaId = GetEquippedPersonaId();

        if (!isOneMore)
        {
            _hasSwitchedThisActorTurn = false;
            _phaseAllowsSwitch = nativePermission;
            _originalPersonaId = equippedPersonaId;
        }
        else
        {
            _phaseAllowsSwitch = nativePermission && !_hasSwitchedThisActorTurn;
            if (_originalPersonaId <= 0)
            {
                _originalPersonaId = equippedPersonaId;
            }
        }

        _lastConfirmedPersonaId = equippedPersonaId;
        SetPersonaPermission(_phaseAllowsSwitch);
        Utils.LogDebug($"Persona switch ready={_phaseAllowsSwitch}, one-more={isOneMore}.");
    }

    private ushort OnBattleMenuInput(nint menu, int flags)
    {
        if (menu == 0 || menu != _mainMenu || !IsProtagonistAction(_currentAction))
        {
            return _menuInputHook!.OriginalFunction(menu, flags);
        }

        if (_phaseAllowsSwitch)
        {
            SetPersonaPermission(true);
        }

        return _menuInputHook!.OriginalFunction(menu, flags);
    }

    private void OnBattlePersonaMenu(nint menu, nint battleInfoAddress)
    {
        _personaMenuHook!.OriginalFunction(menu, battleInfoAddress);

        if (!_phaseAllowsSwitch || !IsProtagonistAction(_currentAction) || battleInfoAddress == 0)
        {
            return;
        }

        BattleAction* action = (BattleAction*)((BattleInfo*)battleInfoAddress)->CurrentAction;
        if (action == null || action != _currentAction || action->CommandType != NativeConstants.PersonaActionCommandType)
        {
            return;
        }

        short personaId = action->PersonaId;
        if (personaId <= 0 || personaId == _lastConfirmedPersonaId)
        {
            SetPersonaPermission(true);
            return;
        }

        if (FindPersonaSlot(personaId) < 0)
        {
            return;
        }

        _lastConfirmedPersonaId = personaId;
        _hasSwitchedThisActorTurn = _originalPersonaId > 0 && personaId != _originalPersonaId;
        SetPersonaPermission(true);
        Utils.LogDebug($"Persona changed to {personaId}; switch used={_hasSwitchedThisActorTurn}.");
    }

    private short GetEquippedPersonaId()
    {
        if (_equippedPersonaSlot == 0 || _personaStock == null)
        {
            return -1;
        }

        int slot = *(short*)_equippedPersonaSlot;
        return (uint)slot < NativeConstants.PersonaCount ? _personaStock[slot].PersonaId : (short)-1;
    }

    private int FindPersonaSlot(short personaId)
    {
        if (personaId <= 0 || _personaStock == null)
        {
            return -1;
        }

        for (int i = 0; i < NativeConstants.PersonaCount; i++)
        {
            if (_personaStock[i].PersonaId == personaId)
            {
                return i;
            }
        }

        return -1;
    }

    private bool HasPersonaPermission() => _currentAction != null && (_currentAction->Flags & NativeConstants.PersonaPermission) != 0;

    private void SetPersonaPermission(bool enabled)
    {
        if (_currentAction == null)
        {
            return;
        }

        _currentAction->Flags = enabled ? (ushort)(_currentAction->Flags | NativeConstants.PersonaPermission) : (ushort)(_currentAction->Flags & ~NativeConstants.PersonaPermission);
    }

    private static bool IsProtagonistAction(BattleAction* action)
    {
        if (action == null || action->LiveFighter == null || action->LiveFighter->Side != 0)
        {
            return false;
        }

        short member = action->LiveFighter->MemberId;
        return member is NativeConstants.MaleProtagonist or NativeConstants.FemaleProtagonist;
    }

    [Function(CallingConventions.Microsoft)] private delegate uint OneMoreCheckDelegate(nint action);
    [Function(CallingConventions.Microsoft)] private delegate void TurnInitDelegate(nint task, nint action);
    [Function(CallingConventions.Microsoft)] private delegate ushort BattleMenuInputDelegate(nint menu, int flags);
    [Function(CallingConventions.Microsoft)] private delegate void BattlePersonaMenuDelegate(nint menu, nint battleInfo);
}
