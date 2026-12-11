using FluentAssertions;
using ImprovedBots.Core.Loadout;
using ImprovedBots.Core.Settings;
using Xunit;

namespace ImprovedBots.Tests.SettingsTests;

public sealed class FeatureEnableLatchTests
{
    [Fact]
    public void BetweenRounds_EnabledFollowsPending()
    {
        bool pending = true;
        var latch = new FeatureEnableLatch(() => pending);

        latch.Enabled.Should().BeTrue();
        latch.Pending.Should().BeTrue();

        pending = false;
        latch.Enabled.Should().BeFalse();
        latch.Pending.Should().BeFalse();
    }

    [Fact]
    public void LatchForRound_IgnoresMidRoundPendingChanges()
    {
        bool pending = true;
        var latch = new FeatureEnableLatch(() => pending);

        latch.LatchForRound();
        latch.Enabled.Should().BeTrue();

        pending = false;
        latch.Pending.Should().BeFalse();
        latch.Enabled.Should().BeTrue();

        latch.ClearRoundLatch();
        latch.Enabled.Should().BeFalse();
    }

    [Fact]
    public void LatchForRound_CapturesDisabledPending()
    {
        bool pending = false;
        var latch = new FeatureEnableLatch(() => pending);

        latch.LatchForRound();
        pending = true;

        latch.Pending.Should().BeTrue();
        latch.Enabled.Should().BeFalse();
    }

    [Fact]
    public void TestOverride_WinsImmediatelyOverLatchAndPending()
    {
        bool pending = true;
        var latch = new FeatureEnableLatch(() => pending);
        latch.LatchForRound();

        latch.SetOverrideForTesting(false);
        latch.Enabled.Should().BeFalse();
        latch.Pending.Should().BeFalse();

        pending = true;
        latch.Enabled.Should().BeFalse();

        latch.SetOverrideForTesting(null);
        latch.Enabled.Should().BeTrue();
    }

    [Fact]
    public void Reset_ClearsLatchAndOverride()
    {
        bool pending = false;
        var latch = new FeatureEnableLatch(() => pending);
        latch.LatchForRound();
        latch.SetOverrideForTesting(true);

        latch.Reset();
        latch.Enabled.Should().BeFalse();
        latch.Pending.Should().BeFalse();
    }

    [Fact]
    public void Constructor_RejectsNullReader()
    {
        var act = () => new FeatureEnableLatch(null!);
        act.Should().Throw<ArgumentNullException>();
    }
}

public sealed class FeatureGateCrossModuleTests
{
    [Fact]
    public void LootAndLootCorpses_ShareOneLatch_SoDisablingGatesBoth()
    {
        bool pending = true;
        var sharedLootingLatch = new FeatureEnableLatch(() => pending);
        sharedLootingLatch.LatchForRound();

        // Production: LootCorpsesSettings.Enabled => LootSettings.Enabled (same latch).
        bool LootEnabled() => sharedLootingLatch.Enabled;
        bool LootCorpsesEnabled() => sharedLootingLatch.Enabled;

        LootEnabled().Should().BeTrue();
        LootCorpsesEnabled().Should().BeTrue();

        pending = false;
        // Still latched on for this round.
        LootEnabled().Should().BeTrue();
        LootCorpsesEnabled().Should().BeTrue();

        sharedLootingLatch.ClearRoundLatch();
        sharedLootingLatch.LatchForRound();
        LootEnabled().Should().BeFalse();
        LootCorpsesEnabled().Should().BeFalse();
    }

    [Fact]
    public void MineAndLoot_LatchesAreIndependent()
    {
        bool lootPending = false;
        bool minePending = true;
        var loot = new FeatureEnableLatch(() => lootPending);
        var mine = new FeatureEnableLatch(() => minePending);
        loot.LatchForRound();
        mine.LatchForRound();

        loot.Enabled.Should().BeFalse();
        mine.Enabled.Should().BeTrue();
        FeatureGateRules.ShouldAcceptMissionCommand(mine.Enabled, isCancel: false).Should().BeTrue();
        FeatureGateRules.ShouldAcceptMissionCommand(loot.Enabled, isCancel: false).Should().BeFalse();
    }

    [Fact]
    public void LoadoutDisabled_StillAllowsMineAndLootCorpsesToUseSharedReservations()
    {
        bool loadoutPending = false;
        var loadout = new FeatureEnableLatch(() => loadoutPending);
        loadout.LatchForRound();

        FeatureGateRules.ShouldRunLoadoutBehavior(loadout.Enabled).Should().BeFalse();

        // Shared reservation table is not owned by the Loadout soft-gate.
        var reservations = new ItemReservationManager();
        const ushort cutterId = 42;
        const ushort minerBotId = 7;
        const ushort otherBotId = 8;

        reservations.TryReserve(cutterId, minerBotId, nowSeconds: 10.0).Should().BeTrue();
        reservations.IsReservedByOther(cutterId, otherBotId, nowSeconds: 11.0).Should().BeTrue();

        FeatureGateRules.ShouldBlockCleanupForLoadoutPath(
                loadoutFeatureEnabled: loadout.Enabled,
                reservedByOther: reservations.IsReservedByOther(cutterId, otherBotId, nowSeconds: 11.0),
                protectedByLoadoutAssignment: true)
            .Should().BeTrue("Mine/LootCorpses borrows must stay cleanup-protected while Loadout is off");

        FeatureGateRules.ShouldBlockCleanupForLoadoutPath(
                loadoutFeatureEnabled: loadout.Enabled,
                reservedByOther: false,
                protectedByLoadoutAssignment: true)
            .Should().BeFalse("assignment protection is Loadout-feature-only");
    }

    [Fact]
    public void LoadoutEnabled_BlocksCleanupForBothReservationsAndAssignments()
    {
        var loadout = new FeatureEnableLatch(() => true);
        loadout.LatchForRound();

        FeatureGateRules.ShouldBlockCleanupForLoadoutPath(
                loadoutFeatureEnabled: loadout.Enabled,
                reservedByOther: true,
                protectedByLoadoutAssignment: false)
            .Should().BeTrue();

        FeatureGateRules.ShouldBlockCleanupForLoadoutPath(
                loadoutFeatureEnabled: loadout.Enabled,
                reservedByOther: false,
                protectedByLoadoutAssignment: true)
            .Should().BeTrue();

        FeatureGateRules.ShouldBlockCleanupForLoadoutPath(
                loadoutFeatureEnabled: loadout.Enabled,
                reservedByOther: false,
                protectedByLoadoutAssignment: false)
            .Should().BeFalse();
    }

    [Fact]
    public void AutoBuild_MasterGateSitsAboveConfigPause()
    {
        FeatureGateRules.IsAutoBuildDispatchEnabled(featureEnabled: true, configEnabled: true).Should().BeTrue();
        FeatureGateRules.IsAutoBuildDispatchEnabled(featureEnabled: true, configEnabled: false).Should().BeFalse();
        FeatureGateRules.IsAutoBuildDispatchEnabled(featureEnabled: false, configEnabled: true).Should().BeFalse();
        FeatureGateRules.IsAutoBuildDispatchEnabled(featureEnabled: false, configEnabled: false).Should().BeFalse();
    }

    [Fact]
    public void AutoBuild_RespectsLatchedMasterGateIndependentlyOfLoadout()
    {
        bool autoPending = false;
        bool loadoutPending = true;
        var autoBuild = new FeatureEnableLatch(() => autoPending);
        var loadout = new FeatureEnableLatch(() => loadoutPending);
        autoBuild.LatchForRound();
        loadout.LatchForRound();

        FeatureGateRules.IsAutoBuildDispatchEnabled(autoBuild.Enabled, configEnabled: true).Should().BeFalse();
        FeatureGateRules.ShouldRunLoadoutBehavior(loadout.Enabled).Should().BeTrue();

        // Auto-build still consults Loadout reservations when both are on; Loadout off must not
        // freeze the shared table Auto-build also reads.
        var reservations = new ItemReservationManager();
        reservations.TryReserve(itemId: 99, botId: 1, nowSeconds: 0.0).Should().BeTrue();

        loadoutPending = false;
        loadout.ClearRoundLatch();
        loadout.LatchForRound();
        FeatureGateRules.ShouldRunLoadoutBehavior(loadout.Enabled).Should().BeFalse();
        reservations.IsReservedByOther(99, botId: 2, nowSeconds: 1.0).Should().BeTrue();
    }

    [Fact]
    public void MissionCommands_AllowCancelWhenFeatureSoftOff()
    {
        FeatureGateRules.ShouldAcceptMissionCommand(featureEnabled: false, isCancel: false).Should().BeFalse();
        FeatureGateRules.ShouldAcceptMissionCommand(featureEnabled: false, isCancel: true).Should().BeTrue();
        FeatureGateRules.ShouldAcceptMissionCommand(featureEnabled: true, isCancel: false).Should().BeTrue();
        FeatureGateRules.ShouldAcceptMissionCommand(featureEnabled: true, isCancel: true).Should().BeTrue();
    }

    [Fact]
    public void MineCanStartWhileLootingDisabled_AndLootCorpsesSharesLootDisable()
    {
        bool lootPending = false;
        bool minePending = true;
        var loot = new FeatureEnableLatch(() => lootPending);
        var mine = new FeatureEnableLatch(() => minePending);
        loot.LatchForRound();
        mine.LatchForRound();

        bool lootCorpsesEnabled = loot.Enabled; // shared with Loot
        FeatureGateRules.ShouldAcceptMissionCommand(lootCorpsesEnabled, isCancel: false).Should().BeFalse();
        FeatureGateRules.ShouldAcceptMissionCommand(mine.Enabled, isCancel: false).Should().BeTrue();
    }
}
