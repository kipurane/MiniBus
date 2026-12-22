namespace MiniBus.Tooling.Core;

public sealed record DeploymentCheck(string Check, string Status, string Detail)
{
    public static DeploymentCheck Evaluate(string check, bool passed, string failure) =>
        passed ? new(check, "pass", "") : new(check, "fail", failure);

    public static DeploymentCheck Blocked(string check) => new(check, "blocked", "Access denied.");

    public static DeploymentCheck Unavailable(string check, string reason) => new(check, "unavailable", reason);
}
