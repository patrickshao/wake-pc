using System.ComponentModel;
using System.Diagnostics;

namespace WakePcBridge;

internal static class SystemRegistration
{
    public const string FirewallRuleName = "Wake PC Sleep Bridge";
    public const string LegacyTaskName = "Wake PC Sleep Bridge";
    private const string UrlAcl = "D:(A;;GX;;;BU)";

    internal enum RegistrationState { Missing, Current, Mismatched }

    public static int Configure()
    {
        const int port = BridgeConfig.DefaultPort;
        RequireAdministrator();
        BridgeSelfTest.RunPureTests();
        StopOtherBridgeProcesses();
        DeleteLegacyScheduledTask();

        // Inspect both before changing either. A failed query must not trigger a reset.
        RegistrationState firewall = GetFirewallState(port);
        RegistrationState url = GetUrlState(port);
        if (firewall == RegistrationState.Current && url == RegistrationState.Current)
        {
            return 0;
        }

        bool addedUrl = false;
        bool addedFirewall = false;
        try
        {
            if (url != RegistrationState.Current)
            {
                if (url == RegistrationState.Mismatched)
                {
                    DeleteUrl(port);
                }
                RunNetsh(["http", "add", "urlacl", $"url=http://+:{port}/", $"sddl={UrlAcl}"]);
                addedUrl = true;
            }
            if (firewall != RegistrationState.Current)
            {
                if (firewall == RegistrationState.Mismatched)
                {
                    DeleteFirewall();
                }
                RunNetsh(
                    [
                        "advfirewall", "firewall", "add", "rule",
                        $"name={FirewallRuleName}", "dir=in", "action=allow",
                        "enable=yes", "protocol=TCP", $"localport={port}",
                        "remoteip=LocalSubnet", "profile=private,public",
                    ]);
                addedFirewall = true;
            }
            VerifyNetworkRegistration(port);
            return 0;
        }
        catch
        {
            if (addedFirewall)
            {
                DeleteFirewall(ignoreFailure: true);
            }
            if (addedUrl)
            {
                DeleteUrl(port, ignoreFailure: true);
            }
            throw;
        }
    }

    public static int Unconfigure()
    {
        RequireAdministrator();
        StopOtherBridgeProcesses();
        DeleteLegacyScheduledTask();
        DeleteFirewall(ignoreFailure: true);
        DeleteUrl(BridgeConfig.DefaultPort, ignoreFailure: true);
        return 0;
    }

    private static RegistrationState GetFirewallState(int port)
    {
        // INetFwPolicy2 gives typed values independent of the Windows display language.
        // Item(name) alone would miss duplicate rules with the same display name.
        Type policyType = Type.GetTypeFromProgID("HNetCfg.FwPolicy2", throwOnError: true)!;
        dynamic policy = Activator.CreateInstance(policyType)!;
        return ClassifyFirewallRules((System.Collections.IEnumerable)policy.Rules, port);
    }

    internal static RegistrationState ClassifyFirewallRules(System.Collections.IEnumerable rules, int port)
    {
        bool found = false;
        foreach (dynamic rule in rules)
        {
            if (!string.Equals((string)rule.Name, FirewallRuleName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (found || !MatchesFirewallRule((object)rule, port))
            {
                return RegistrationState.Mismatched;
            }
            found = true;
        }
        return found ? RegistrationState.Current : RegistrationState.Missing;
    }

    private static bool MatchesFirewallRule(dynamic rule, int port)
    {
        const int inbound = 1, allow = 1, privateAndPublic = 2 | 4;
        return rule.Enabled && rule.Direction == inbound && rule.Action == allow &&
            rule.Profiles == privateAndPublic &&
            rule.Protocol == (int)System.Net.Sockets.ProtocolType.Tcp &&
            rule.LocalPorts == port.ToString(System.Globalization.CultureInfo.InvariantCulture) &&
            rule.RemotePorts == "*" && rule.LocalAddresses == "*" &&
            string.Equals((string?)rule.RemoteAddresses, "LocalSubnet", StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrEmpty((string?)rule.ApplicationName) &&
            string.IsNullOrEmpty((string?)rule.ServiceName) &&
            string.IsNullOrEmpty((string?)rule.LocalAppPackageId) &&
            string.IsNullOrEmpty((string?)rule.LocalUserAuthorizedList) &&
            string.IsNullOrEmpty((string?)rule.RemoteUserAuthorizedList) &&
            string.IsNullOrEmpty((string?)rule.RemoteMachineAuthorizedList) &&
            rule.Interfaces is null && rule.InterfaceTypes == "All" &&
            rule.EdgeTraversalOptions == 0 && rule.SecureFlags == 0;
    }

    private static RegistrationState GetUrlState(int port)
    {
        string prefix = $"http://+:{port}/";
        string output = RunNetsh(["http", "show", "urlacl", $"url={prefix}"]);
        return ClassifyUrlReservation(output, prefix);
    }

    internal static RegistrationState ClassifyUrlReservation(string output, string prefix)
    {
        // A missing reservation also returns exit code zero. Only match the
        // invariant URL and SDDL tokens, never the translated field labels.
        string[] fields = output.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (!fields.Contains(prefix))
        {
            return RegistrationState.Missing;
        }
        return fields.Contains(UrlAcl) ? RegistrationState.Current : RegistrationState.Mismatched;
    }

    private static void VerifyNetworkRegistration(int port)
    {
        if (GetFirewallState(port) != RegistrationState.Current ||
            GetUrlState(port) != RegistrationState.Current)
        {
            throw new InvalidOperationException("Wake PC network registration did not match the expected settings.");
        }
    }

    private static void DeleteFirewall(bool ignoreFailure = false) =>
        RunNetsh(["advfirewall", "firewall", "delete", "rule", $"name={FirewallRuleName}"], ignoreFailure);

    private static void DeleteUrl(int port, bool ignoreFailure = false) =>
        RunNetsh(["http", "delete", "urlacl", $"url=http://+:{port}/"], ignoreFailure);

    private static void DeleteLegacyScheduledTask()
    {
        RunNative(
            Path.Combine(Environment.SystemDirectory, "schtasks.exe"),
            [
                "/Delete",
                "/TN",
                LegacyTaskName,
                "/F",
            ],
            ignoreFailure: true);
    }

    private static void StopOtherBridgeProcesses()
    {
        int currentProcessId = Environment.ProcessId;
        Process[] processes = Process.GetProcessesByName("WakePcBridge");
        foreach (Process process in processes)
        {
            using (process)
            {
                if (process.Id == currentProcessId)
                {
                    continue;
                }

                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception exception) when (
                    exception is InvalidOperationException or Win32Exception or
                    NotSupportedException)
                {
                }
            }
        }

        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            Process[] remaining = Process.GetProcessesByName("WakePcBridge");
            bool allStopped;
            try
            {
                allStopped = remaining.All(
                    process => process.Id == currentProcessId);
            }
            finally
            {
                foreach (Process process in remaining)
                {
                    process.Dispose();
                }
            }

            if (allStopped)
            {
                return;
            }

            Thread.Sleep(100);
        }

        throw new InvalidOperationException(
            "Another Wake PC Sleep Bridge process could not be stopped.");
    }

    private static string RunNetsh(
        IReadOnlyList<string> arguments,
        bool ignoreFailure = false) =>
        RunNative(
            Path.Combine(Environment.SystemDirectory, "netsh.exe"),
            arguments,
            ignoreFailure);

    private static string RunNative(
        string executable,
        IReadOnlyList<string> arguments,
        bool ignoreFailure)
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo
            {
                FileName = executable,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            },
        };
        foreach (string argument in arguments)
        {
            process.StartInfo.ArgumentList.Add(argument);
        }

        if (!process.Start())
        {
            throw new InvalidOperationException(
                $"{Path.GetFileName(executable)} could not be started.");
        }

        Task<string> standardOutput = process.StandardOutput.ReadToEndAsync();
        Task<string> standardError = process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        Task.WaitAll(standardOutput, standardError);
        if (process.ExitCode == 0 || ignoreFailure)
        {
            return standardOutput.Result;
        }

        string detail = string.Join(
            " ",
            new[] { standardOutput.Result, standardError.Result }
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => BridgeLog.Redact(value.Trim())));
        if (detail.Length > 1_000)
        {
            detail = detail[^1_000..];
        }

        throw new InvalidOperationException(
            $"{Path.GetFileName(executable)} failed with exit code " +
            $"{process.ExitCode}: {detail}");
    }

    private static void RequireAdministrator()
    {
        if (!Program.IsElevated())
        {
            throw new InvalidOperationException(
                "System registration requires administrator privileges.");
        }
    }
}
