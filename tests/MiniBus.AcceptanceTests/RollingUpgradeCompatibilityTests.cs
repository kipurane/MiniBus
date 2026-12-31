using MiniBus.Core.Sagas;
using MiniBus.Persistence.Sql;

namespace MiniBus.AcceptanceTests;

public sealed class RollingUpgradeCompatibilityTests
{
    [Fact]
    public void WorkerRegistrations_PreserveReleasedSqlKeyAcrossAssemblyVersions()
    {
        var old = Assert.Single(RollingUpgradeScenario.OldRegistry().Definitions);
        var current = Assert.Single(RollingUpgradeScenario.CurrentRegistry().Definitions);
        Assert.NotSame(old.SagaType.Assembly, current.SagaType.Assembly);
        Assert.Equal(new Version(1, 0, 0, 0), old.SagaType.Assembly.GetName().Version);
        Assert.Equal(new Version(2, 0, 0, 0), current.SagaType.Assembly.GetName().Version);
        RequireCompatibleKey(old, RollingUpgradeScenario.ReleasedKey);
        RequireCompatibleKey(current, RollingUpgradeScenario.ReleasedKey);
    }

    [Fact]
    public void WorkerRegistration_RejectsVersionOnlyDifferenceInDeployedKey()
    {
        var current = Assert.Single(RollingUpgradeScenario.CurrentRegistry().Definitions);
        var incompatible = RollingUpgradeScenario.ReleasedKey.Replace("Version=1.", "Version=2.");
        Assert.Throws<InvalidOperationException>(() => RequireCompatibleKey(current, incompatible));
    }

    private static void RequireCompatibleKey(SagaDefinition registration, string deployedKey)
    {
        var candidate = SqlSagaDataSerializer.GetDataTypeName(registration.DataType);
        if (!string.Equals(deployedKey, candidate, StringComparison.Ordinal))
            throw new InvalidOperationException($"Migrate SQL saga key '{deployedKey}' before deploying '{candidate}'.");
    }
}
