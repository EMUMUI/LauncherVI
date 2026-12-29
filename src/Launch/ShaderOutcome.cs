namespace LauncherVI;

internal enum PrecompileOutcome { Aborted, Succeeded, Skipped }

internal static class ShaderOutcome
{
    internal static PrecompileOutcome Resolve(bool success, bool required, CancellationToken token)
    {
        if (token.IsCancellationRequested) return PrecompileOutcome.Aborted;
        if (success) return PrecompileOutcome.Succeeded;
        return required ? PrecompileOutcome.Aborted : PrecompileOutcome.Skipped;
    }
}
