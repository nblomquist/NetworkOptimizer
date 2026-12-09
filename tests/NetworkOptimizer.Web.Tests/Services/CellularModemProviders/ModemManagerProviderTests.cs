using System.Text.Json;
using NetworkOptimizer.Monitoring.Models;
using NetworkOptimizer.Monitoring.Providers;
using NetworkOptimizer.Web.Services.CellularModemProviders;
using NetworkOptimizer.Web.Services.Ssh;
using Xunit;

namespace NetworkOptimizer.Web.Tests.Services.CellularModemProviders;

public class ModemManagerProviderTests
{
    private const string PathPrefix = "/org/freedesktop/ModemManager1/Modem/";
    private const string Mmcli = "LC_ALL=C mmcli --timeout=5 -J";
    private static readonly ModemPollContext Context = new() { Id = 1, Host = "router", Name = "Backup" };

    // Shape emitted by mmcli 1.24. Machine output uses strings for measurements and yes/no for freshness.
    private static string Status(int index, string bus = "1-1.2", string port = "cdc-wdm0",
        string quality = "32", string recent = "no") => $$"""
        { "modem": {
          "dbus-path": "{{PathPrefix}}{{index}}",
          "generic": { "state": "connected", "model": "RM520N-GL", "manufacturer": "Quectel",
                       "access-technologies": ["5gnr"], "physdev": "/sys/devices/usb1/1-1/{{bus}}",
                       "primary-port": "{{port}}", "signal-quality": { "value": "{{quality}}", "recent": "{{recent}}" } },
          "3gpp": { "operator-name": "T-Mobile", "registration-state": "home" }
        } }
        """;

    private static SshCommandResult Ok(string output) => new() { Success = true, Output = output };
    private static SshCommandResult List(params int[] ids) =>
        Ok(JsonSerializer.Serialize(new Dictionary<string, string[]> { ["modem-list"] = ids.Select(i => PathPrefix + i).ToArray() }));

    // Consume the exact read-only command sequence, including its dynamically discovered object path.
    private static async Task<PollResult<CellularModemStats>> Collect(string selector,
        params (string command, SshCommandResult result)[] expected)
    {
        var queue = new Queue<(string command, SshCommandResult result)>(expected);
        var result = await ModemManagerProvider.CollectAsync(Context with { TransportPath = selector }, command =>
        {
            var next = queue.Dequeue();
            Assert.Equal($"{Mmcli} {next.command}", command);
            return Task.FromResult(next.result);
        });
        Assert.Empty(queue);
        return result;
    }

    [Theory]
    [InlineData("unsupported")]
    [InlineData("invalid JSON")]
    [InlineData("""{"modem":{"signal":{"5g":{"rsrp":"--"}}}}""")]
    public async Task CachedQualitySurvivesMissingExtendedSignals(string signal)
    {
        var response = signal == "unsupported" ? new SshCommandResult { ExitCode = 1, Error = signal } : Ok(signal);
        var result = await Collect("", ("-L", List(7)), ($"-m {PathPrefix}7", Ok(Status(7))),
            ($"-m {PathPrefix}7 --signal-get", response));
        var stats = Assert.IsType<CellularModemStats>(result.Stats);
        Assert.Equal("connected", stats.ModemState);
        Assert.Equal("home", stats.RegistrationState);
        Assert.Equal("RM520N-GL", stats.ModuleModel);
        Assert.Equal("T-Mobile", stats.Carrier);
        Assert.Equal(32, stats.SignalQuality);
        Assert.False(stats.SignalQualityRecent);
        Assert.Null(stats.FreshSignalQuality);
        Assert.Equal(CellularNetworkMode.Nr5g, stats.NetworkMode);
        Assert.Null(stats.Lte);
        Assert.Null(stats.Nr5g);
        Assert.NotNull(stats.SignalReadWarning);
    }

    [Theory]
    [InlineData("cdc-wdm1")]
    [InlineData("1-1.2")]
    public async Task SelectsExactModemAndPreservesRadioMeasurements(string selector)
    {
        var result = await Collect(selector, ("-L", List(9, 3)),
            ($"-m {PathPrefix}9", Ok(Status(9, "1-1.20"))),
            ($"-m {PathPrefix}3", Ok(Status(3, port: "cdc-wdm1", quality: "0", recent: "yes"))),
            ($"-m {PathPrefix}3 --signal-get", Ok("""
            {"modem":{"signal":{"lte":{"rsrp":"-98.5","snr":"0","rsrq":"--"},"5g":{"rsrp":"-87","snr":"11.5"}}}}
            """)));
        var stats = Assert.IsType<CellularModemStats>(result.Stats);
        Assert.Equal(0, stats.FreshSignalQuality);
        Assert.Equal(0, stats.Lte?.Snr);
        Assert.Equal(-98.5, stats.Lte?.Rsrp);
        Assert.Null(stats.Lte?.Rsrq);
        Assert.Equal(-87, stats.Nr5g?.Rsrp);
        Assert.Null(stats.SignalReadWarning);
    }

    [Fact]
    public async Task MissingQualityIsUnavailableEvenWithRadioMeasurements()
    {
        var result = await Collect("", ("-L", List(4)), ($"-m {PathPrefix}4", Ok(Status(4, quality: "--", recent: "--"))),
            ($"-m {PathPrefix}4 --signal-get", Ok("""{"modem":{"signal":{"lte":{"rssi":"-72.5"}}}}""")));
        Assert.Null(result.Stats!.SignalQuality);
        Assert.Null(result.Stats.SignalQualityRecent);
        Assert.Equal(-72.5, result.Stats.Lte?.Rssi);
        Assert.Null(result.Stats.Lte?.Rsrp);
        Assert.Equal(CellularNetworkMode.Nr5g, result.Stats.NetworkMode);
    }

    [Fact]
    public async Task NoModemAmbiguousModemAndMissingSelectorExplainFailure()
    {
        Assert.Contains("no modems", (await Collect("", ("-L", List()))).FailureReason);
        Assert.Contains("multiple modems", (await Collect("", ("-L", List(0, 1)))).FailureReason);
        var missing = await Collect("1-1.20", ("-L", List(1)), ($"-m {PathPrefix}1", Ok(Status(1))));
        Assert.Contains("No modem matches", missing.FailureReason);
    }

    [Fact]
    public async Task RejectsMalformedListingBeforeBuildingAnyCommand()
    {
        var result = await Collect("", ("-L", Ok("""{"modem-list":["not-a-modem-path"]}""")));
        Assert.False(result.Success);
        Assert.Contains("Invalid mmcli", result.FailureReason);
    }

    [Fact]
    public async Task MissingMmcliAndFailedBasicReadAreFailures()
    {
        var missing = await Collect("", ("-L", new SshCommandResult { ExitCode = 127 }));
        Assert.Contains("mmcli was not found", missing.FailureReason);
        var lost = await Collect("", ("-L", List(7)), ($"-m {PathPrefix}7", new SshCommandResult { ExitCode = 1, Error = "modem disappeared" }));
        Assert.Contains("disappeared", lost.FailureReason);
    }
}
