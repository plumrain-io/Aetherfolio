using Aetherfolio.Core;

internal static class MapOpenAttemptTests
{
    public static void Register(Action<string, Action> test)
    {
        test("Map open reports success only when the map service accepts the request", () =>
        {
            var attempts = 0;
            var opened = MapOpenAttempt.Execute(
                () => MapOpenBlockReason.None,
                () =>
                {
                    attempts++;
                    return true;
                });

            if (!opened.Opened || opened.Reason != MapOpenBlockReason.None || attempts != 1)
                throw new Exception("Expected one accepted map open.");
        });

        test("Map open preserves the first block reason and does not call the map service", () =>
        {
            var attempts = 0;
            var blocked = MapOpenAttempt.Execute(
                () => MapOpenBlockReason.RuntimeNotReady,
                () =>
                {
                    attempts++;
                    return true;
                });

            if (blocked.Opened || blocked.Reason != MapOpenBlockReason.RuntimeNotReady || attempts != 0)
                throw new Exception("A blocked map request must not reach the map service.");
        });

        test("Map open records a rejected native request as a failure", () =>
        {
            var rejected = MapOpenAttempt.Execute(
                () => MapOpenBlockReason.None,
                () => false);

            if (rejected.Opened || rejected.Reason != MapOpenBlockReason.MapRejected)
                throw new Exception("A rejected native map request must be reported as blocked.");
        });
    }
}
