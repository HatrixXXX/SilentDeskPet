using System;
using System.Collections.Generic;
using System.Globalization;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace SilentDeskPetCompanion;

public sealed class GameStateObserver
{
    private readonly PetBridgeClient bridge;
    private readonly HashSet<string> reportedErrors = new();
    private RunState? lastRun;
    private string lastCharId = "";
    private bool wasInCombat;
    private string activeCombatKind = "normal";
    private int lastHp = -1;
    private bool wasGameOver;
    private double damageCooldown;
    private double accumulated;

    public GameStateObserver(PetBridgeClient bridge) => this.bridge = bridge;

    public void Tick(double dt)
    {
        try
        {
            damageCooldown = Math.Max(0, damageCooldown - dt);
            accumulated += dt;
            if (accumulated < 0.20) return;
            accumulated %= 0.20;
            Observe();
        }
        catch (Exception error)
        {
            if (reportedErrors.Add(error.Message))
                Log.Error("SilentDeskPetCompanion observer: " + error.Message);
        }
    }

    private void Observe()
    {
        RunState? run = RunManager.Instance?.DebugOnlyGetState();
        if (run == null)
        {
            lastRun = null;
            lastCharId = "";
            wasInCombat = false;
            activeCombatKind = "normal";
            lastHp = -1;
            wasGameOver = false;
            damageCooldown = 0;
            return;
        }

        var me = LocalContext.GetMe(run);
        var creature = me?.Creature;
        if (me == null || creature == null) return;
        string charId = me.Character?.Id?.Entry?.ToLowerInvariant() ?? "";
        int hp = creature.CurrentHp;
        bool inCombat = CombatManager.Instance?.IsInProgress == true;
        bool gameOver = run.IsGameOver;
        RoomType roomType = run.CurrentRoom is CombatRoom room ? room.RoomType : RoomType.Unassigned;

        if (!ReferenceEquals(run, lastRun))
        {
            lastRun = run;
            lastCharId = charId;
            lastHp = hp;
            wasInCombat = false;
            wasGameOver = gameOver;
            activeCombatKind = "normal";
            damageCooldown = 0;
            bridge.SendEvent("run_start", charId);
        }

        if (inCombat && !wasInCombat)
        {
            activeCombatKind = roomType switch
            {
                RoomType.Boss => "boss",
                RoomType.Elite => "elite",
                _ => "normal"
            };
            bridge.SendEvent("combat_start", activeCombatKind);
        }

        if (hp > 0 && hp < lastHp && damageCooldown <= 0)
        {
            bridge.SendEvent("player_damaged", (lastHp - hp).ToString(CultureInfo.InvariantCulture));
            damageCooldown = 2.5;
        }

        if (wasInCombat && !inCombat && !creature.IsDead && !gameOver)
            bridge.SendEvent(activeCombatKind == "boss" ? "boss_victory" : "combat_victory", activeCombatKind);
        if (!wasGameOver && gameOver && !creature.IsDead)
            bridge.SendEvent("run_victory", lastCharId);

        lastHp = hp;
        wasInCombat = inCombat;
        wasGameOver = gameOver;
    }
}
