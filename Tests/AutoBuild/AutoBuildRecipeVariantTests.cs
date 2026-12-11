using System.Collections.Generic;
using FluentAssertions;
using ImprovedBots.Core.AutoBuild;
using Xunit;

namespace ImprovedBots.Tests.AutoBuild;

public class AutoBuildRecipeVariantTests
{
    private static readonly string[] UraniumIngredientTags = ["uranium"];
    private static readonly string[] FuelRodIngredientTags = ["fuelrod"];

    [Fact]
    public void ConfigAndXml_PreserveMultipleRecipeVariantsForSamePrefab()
    {
        var config = new AutoBuildConfig();
        config.AddOrUpdateEntry(new AutoBuildEntry("fuelrod", minCount: 4, recipeHash: 1001));
        config.AddOrUpdateEntry(new AutoBuildEntry("fuelrod", minCount: 2, recipeHash: 2002));

        config.Entries.Should().HaveCount(2);
        config.Entries[0].RecipeHash.Should().Be(1001);
        config.Entries[1].RecipeHash.Should().Be(2002);

        var xml = AutoBuildXmlSerializer.ConfigToXml(config);
        var roundTripped = AutoBuildXmlSerializer.ConfigFromXml(xml);

        roundTripped.Entries.Should().HaveCount(2);
        roundTripped.Entries[0].RecipeHash.Should().Be(1001);
        roundTripped.Entries[1].RecipeHash.Should().Be(2002);

        roundTripped.RemoveEntry("fuelrod", 1001).Should().BeTrue();
        roundTripped.Entries.Should().ContainSingle(e => e.RecipeHash == 2002);
    }

    [Fact]
    public void Planner_AllowsSpentSelfPrefabIngredient_ForRecycleRecipe()
    {
        var recycleEntry = new AutoBuildEntry("fuelrod", minCount: 2, recipeHash: 9999);
        var config = new AutoBuildConfig { Enabled = true };
        config.Entries.Add(recycleEntry);

        var input = new AutoBuildPlanInput
        {
            Config = config,
            NowSeconds = 10.0,
            Machines = new[] { new MachineSnapshot(10, IsFree: true, IsDeconstructor: false) },
            Entries = new[]
            {
                new EntryEvaluationInput
                {
                    Entry = recycleEntry,
                    IsCraftable = true,
                    CanDeconstruct = true,
                    StorageCount = 1,
                    CandidateFabricatorIds = new ushort[] { 10 },
                    BuilderBots = new[]
                    {
                        new BuilderBotSnapshot(1, "Althea", new QualityDistribution(false, true, 0, 0, 1f, 0f, 0f, 0f), 1, 10f, IsBusy: false, CapabilitySignature: 1)
                    },
                    Requirements = new[]
                    {
                        new RecipeRequirementSnapshot(UraniumIngredientTags, 1, 0.5f, 1.0f, true, "Uranium"),
                        new RecipeRequirementSnapshot(FuelRodIngredientTags, 1, 0.0f, 0.1f, false, "Fuel Rod (<=10%)")
                    },
                    IngredientPool = new[]
                    {
                        new IngredientCandidateSnapshot(50, "uranium", 0, 100f, false, true, 100f, true),
                        new IngredientCandidateSnapshot(51, "fuelrod", 0, 100f, false, true, 50f, true),  // full rod - must NOT be picked!
                        new IngredientCandidateSnapshot(52, "fuelrod", 0, 0f, false, true, 150f, true)    // empty rod - MUST be picked!
                    }
                }
            }
        };

        var result = AutoBuildPlanner.Evaluate(input);
        result.Actions.Should().ContainSingle();
        result.Actions[0].RecipeHash.Should().Be(9999);
        result.Actions[0].IngredientItemIds.Should().BeEquivalentTo(new ushort[] { 50, 52 });
        result.Statuses.Should().ContainSingle(s => s.RecipeHash == 9999 && s.Status == AutoBuildStatusCode.Building);
    }
}
