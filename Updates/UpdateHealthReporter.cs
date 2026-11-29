using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace LauncherVI.Updates;

public static class UpdateHealthReporter
{
    public static async Task<bool> ReportIfRequestedAsync(string[] commandLineArguments, CancellationToken cancellationToken = default)
    {
        if (commandLineArguments.Length == 0 || commandLineArguments[0] != "--launchervi-health-v1") return false;
        if (commandLineArguments.Length != 4 || !System.Text.RegularExpressions.Regex.IsMatch(commandLineArguments[1], @"\ALauncherVI-[a-f0-9]{32}\z")
            || !System.Text.RegularExpressions.Regex.IsMatch(commandLineArguments[2], @"\A[a-f0-9]{64}\z") || !UpdateVersion.IsValid(commandLineArguments[3]))
            throw new ArgumentException("Invalid Launcher VI update-health arguments.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        await using var pipe = new NamedPipeClientStream(".", commandLineArguments[1], PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(timeout.Token);
        byte[] request = JsonSerializer.SerializeToUtf8Bytes(new { protocol = 1, nonce = commandLineArguments[2], version = commandLineArguments[3], processId = Environment.ProcessId });
        await pipe.WriteAsync(request, timeout.Token); await pipe.WriteAsync("\n"u8.ToArray(), timeout.Token); await pipe.FlushAsync(timeout.Token);
        byte[] response = new byte[16];
        int length = 0;
        while (length < response.Length)
        {
            int count = await pipe.ReadAsync(response.AsMemory(length, 1), timeout.Token);
            if (count == 0)
                return false;
            if (response[length++] == (byte)'\n')
                return Encoding.ASCII.GetString(response, 0, length) == "READY\n";
        }
        return false;
    }
}
