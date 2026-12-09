using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using NetworkOptimizer.Monitoring.Models;
using NetworkOptimizer.Monitoring.Providers;
using NetworkOptimizer.Web.Services.Ssh;

namespace NetworkOptimizer.Web.Services.CellularModemProviders;

/// <summary>Reads the router's existing ModemManager service through its mmcli client.</summary>
public sealed class ModemManagerProvider(SshClientService ssh, ILogger<ModemManagerProvider> logger) : ICellularModemProvider
{
    public string ProviderKey => ModemProviderKeys.ModemManager;
    public string DisplayName => "ModemManager / mmcli (SSH)";

    private const string Mmcli = "LC_ALL=C mmcli --timeout=5 -J";
    private static readonly Regex ModemPath = new(@"\A/org/freedesktop/ModemManager1/Modem/[0-9]+\z");

    public async Task<PollResult<CellularModemStats>> PollAsync(ModemPollContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var connection = await SshConnectionInfo.FromModemAsync(context);
            if (!connection.HasCredentials)
                return PollResult<CellularModemStats>.Failed("SSH credentials are not configured for this modem.");

            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(20));
            async Task<SshCommandResult> Run(string command)
            {
                deadline.Token.ThrowIfCancellationRequested();
                var result = await ssh.ExecuteCommandAsync(connection, command, TimeSpan.FromSeconds(7), deadline.Token);
                deadline.Token.ThrowIfCancellationRequested();
                return result;
            }
            return await CollectAsync(context, Run);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return PollResult<CellularModemStats>.Failed("Timed out collecting ModemManager status.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning("ModemManager poll failed on {Name}: {Reason}", context.Name, ex.GetType().Name);
            return PollResult<CellularModemStats>.Failed(SshFailureSummary.Describe(ex.Message, context.Host));
        }
    }

    public async Task<(bool success, string message)> TestConnectionAsync(ModemPollContext context, CancellationToken cancellationToken = default)
    {
        var result = await PollAsync(context, cancellationToken);
        if (result.Stats is not { } stats)
            return (false, result.FailureReason!);

        return (true, $"ModemManager: {stats.ModuleModel ?? "modem"} is {stats.ModemState}. {stats.SignalReadWarning}".TrimEnd());
    }

    // Only validated, discovered D-Bus paths enter shell commands. A configured selector is matched locally.
    internal static async Task<PollResult<CellularModemStats>> CollectAsync(ModemPollContext context, Func<string, Task<SshCommandResult>> run)
    {
        var list = await run($"{Mmcli} -L");
        if (!list.Success)
            return Failure(list, context.Host);

        try
        {
            using var listing = JsonDocument.Parse(list.Output);
            var paths = Field(listing.RootElement, "modem-list");
            if (paths.ValueKind != JsonValueKind.Array)
                throw new JsonException();
            var selector = context.TransportPath?.Trim() ?? "";
            if (paths.GetArrayLength() == 0)
                return PollResult<CellularModemStats>.Failed("ModemManager reports no modems.");
            if (paths.GetArrayLength() > 1 && selector.Length == 0)
                return PollResult<CellularModemStats>.Failed("ModemManager reports multiple modems. Enter a primary port or physical USB bus in Settings.");

            CellularModemStats? selected = null;
            string? selectedPath = null;
            foreach (var entry in paths.EnumerateArray())
            {
                var path = Scalar(entry);
                if (path is null || !ModemPath.IsMatch(path))
                    throw new JsonException();

                var response = await run($"{Mmcli} -m {path}");
                if (!response.Success)
                    return Failure(response, context.Host);

                using var status = JsonDocument.Parse(response.Output);
                var modem = Field(status.RootElement, "modem");
                var core = Field(modem, "generic");
                var state = Value(core, "state");
                if (state == null || Value(modem, "dbus-path") != path)
                    throw new JsonException();

                if (selector.Length > 0 && selector != Value(core, "primary-port") &&
                    selector != Path.GetFileName(Value(core, "physdev")) && selector != Path.GetFileName(Value(core, "device")))
                    continue;
                if (selected != null)
                    return PollResult<CellularModemStats>.Failed("More than one modem matches the configured selector.");

                selectedPath = path;
                selected = ParseStatus(context, modem, core, state);
            }

            if (selected == null)
                return PollResult<CellularModemStats>.Failed("No modem matches the configured primary port or USB bus.");

            var signal = await run($"{Mmcli} -m {selectedPath} --signal-get");
            if (signal.Success)
            {
                try
                {
                    using var details = JsonDocument.Parse(signal.Output);
                    var radios = Field(Field(details.RootElement, "modem"), "signal");
                    selected.Lte = ParseRadio(Field(radios, "lte"));
                    selected.Nr5g = ParseRadio(Field(radios, "5g"));
                }
                catch (JsonException)
                {
                    selected.SignalReadWarning = "Could not read mmcli's extended signal response.";
                }
            }
            if (selected.Lte == null && selected.Nr5g == null)
                selected.SignalReadWarning ??= "Extended radio readings are unavailable.";
            selected.Timestamp = DateTime.UtcNow;
            return PollResult<CellularModemStats>.Ok(selected);
        }
        catch (JsonException)
        {
            return PollResult<CellularModemStats>.Failed("Invalid mmcli status. Check that this router supports mmcli -J.");
        }
    }

    private static CellularModemStats ParseStatus(ModemPollContext context, JsonElement modem, JsonElement core, string state)
    {
        var cellular = Field(modem, "3gpp");
        var quality = Field(core, "signal-quality");
        var model = Value(core, "model");
        var registration = Value(cellular, "registration-state");
        var technologies = Field(core, "access-technologies");
        return new CellularModemStats
        {
            ModemHost = context.Host,
            ModemName = context.Name,
            ModemModel = model ?? context.ModemType,
            ModuleModel = model,
            ModuleVendor = Value(core, "manufacturer"),
            SoftwareVersion = Value(core, "revision"),
            ModemState = state,
            RegistrationState = registration ?? "",
            IsRoaming = registration?.StartsWith("roaming", StringComparison.Ordinal) == true,
            Carrier = Value(cellular, "operator-name") ?? Value(cellular, "operator-code") ?? "",
            ReportedAccessTechnologies = technologies.ValueKind == JsonValueKind.Array
                ? technologies.EnumerateArray().Select(Scalar).OfType<string>().ToArray() : [],
            ReportedSignalQuality = int.TryParse(Value(quality, "value"), CultureInfo.InvariantCulture, out var percent)
                && percent is >= 0 and <= 100 ? percent : null,
            SignalQualityRecent = Value(quality, "recent") switch { "yes" => true, "no" => false, _ => null }
        };
    }

    private static PollResult<CellularModemStats> Failure(SshCommandResult result, string host) =>
        PollResult<CellularModemStats>.Failed(result.ExitCode == 127 ? "mmcli was not found on the router."
            : SshFailureSummary.Describe(result.Error, host));

    private static JsonElement Field(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var field) ? field : default;

    private static string? Scalar(JsonElement field)
    {
        var value = field.ValueKind switch
        {
            JsonValueKind.String => field.GetString()?.Trim(),
            JsonValueKind.Number => field.GetRawText(),
            _ => null
        };
        return value is "" or "--" ? null : value;
    }

    private static string? Value(JsonElement obj, string name) => Scalar(Field(obj, name));

    private static SignalInfo? ParseRadio(JsonElement radio)
    {
        double? Read(string key) => double.TryParse(Value(radio, key), NumberStyles.Float,
            CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : null;
        var metrics = new SignalInfo { Rssi = Read("rssi"), Rsrp = Read("rsrp"), Rsrq = Read("rsrq"), Snr = Read("snr") };
        return metrics.HasMeasurements ? metrics : null;
    }
}
