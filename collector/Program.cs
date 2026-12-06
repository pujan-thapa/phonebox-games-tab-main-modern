// PhoneBox Games Tab collector.
// Reads per-process frame data from RTSS and hardware sensors from MSI Afterburner and LibreHardwareMonitor, works out
// which game it is (Steam, Epic, Xbox/Game Pass or a plain .exe), tracks play time and sends everything to PhoneBox.
// While a game runs it also keeps /api/push/playing on (ttl 15 s), so a PhoneBox rule can open the Games tab.
//
// RTSS is required for game FPS. Hardware sensors come from the selected provider; LHM access may require elevation.
//
// Usage: PhoneBoxGamesTab.exe [--port 8765] [--console] [--test] [--force <exe>]
//   --port     port of the PhoneBox agent's local API (default 8765; the installer passes the one in use)
//   --console  prints the state every second
//   --test     prints, for 5 seconds, the frames per second of every process that draws, then exits
//   --force    testing aid: treats the process with that exe name as the game even when it is not in front
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO.MemoryMappedFiles;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using LibreHardwareMonitor.Hardware;

namespace PhoneBoxGamesTab;

static class Program
{
    static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhoneBoxGamesTab");
    static readonly string AppDir = AppContext.BaseDirectory;
    static StreamWriter? _log;
    static bool _console;

    static int Main(string[] args)
    {
        int port = 8765;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is "--port" && i + 1 < args.Length) port = int.Parse(args[++i]);
            else if (args[i] is "--console") _console = true;
            else if (args[i] is "--force" && i + 1 < args.Length) Tracker.Forced = args[++i].Replace(".exe", "", StringComparison.OrdinalIgnoreCase);
        }
        Directory.CreateDirectory(DataDir);

        if (args.Contains("--test"))
        {
            TelemetryMappings.Initialize();
            return Test();
        }

        using var mutex = new Mutex(true, @"Local\PhoneBoxGamesTab", out bool first);
        if (!first) { Console.Error.WriteLine("A collector is already running for this Windows user."); return 2; }

        try { _log = new StreamWriter(new FileStream(Path.Combine(DataDir, "collector.log"), FileMode.Create, FileAccess.Write, FileShare.Read)) { AutoFlush = true }; } catch { }
        Log($"start: agent port {port}, user {Environment.UserName}");
        try { TelemetryMappings.Initialize(); }
        catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException)
        {
            Log("Telemetry mapping load failed: " + ex.Message);
            return 1;
        }

        var tracker = new Tracker(port);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => tracker.Stop();
        tracker.Run();
        return 0;
    }

    public static void Log(string s)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {s}";
        try { _log?.WriteLine(line); } catch { }
        if (_console) Console.WriteLine(line);
    }
    public static bool ConsoleOn => _console;

    static int Test()
    {
        for (int s = 0; s < 5; s++)
        {
            Thread.Sleep(1000);
            var st = Rtss.Read();
            var sensors = Afterburner.Read();
            var lhm = Lhm.Read();
            Console.WriteLine($"--- {s + 1}s");
            if (st.Count == 0) Console.WriteLine(Rtss.LastIssue ?? "RTSS has no active process frame data.");
            foreach (var frame in st.Values.OrderByDescending(x => x.Fps).Take(8))
            {
                string name; try { name = Process.GetProcessById((int)frame.Pid).ProcessName; } catch { name = "?"; }
                Console.WriteLine($"{frame.Fps,6:0} fps  pid {frame.Pid,-6} {name}");
            }
            if (!sensors.Available) Console.WriteLine(Afterburner.LastIssue ?? "Afterburner shared memory is unavailable.");
            Console.WriteLine($"Afterburner: CPU {Sensor(sensors.CpuUsage)}% {Sensor(sensors.CpuTemp)}° {Sensor(sensors.CpuClock)} MHz, GPU {Sensor(sensors.GpuUsage)}% {Sensor(sensors.GpuTemp)}° {Sensor(sensors.GpuClock)} MHz");
            Console.WriteLine($"Afterburner RAM: {Sensor(sensors.RamUsedGb)} GB used, {Sensor(sensors.RamTemp)}°");
            Console.WriteLine($"Afterburner drives: SSD composite {Sensor(sensors.SsdCompTemp)}° #1 {Sensor(sensors.SsdTemp1)}° HDD {Sensor(sensors.HddTemp)}°");
            Console.WriteLine($"VRAM: GPU total {Sensor(sensors.GpuVramUsedGb * 1024)} MB / {Sensor(sensors.GpuVramTotalGb, "0.00")} GB; process {Sensor(sensors.GpuVramProcessGb * 1024)} MB");
            if (!lhm.Available) Console.WriteLine(Lhm.LastIssue ?? "LibreHardwareMonitor is unavailable.");
            Console.WriteLine($"LHM CPU: {Sensor(lhm.CpuUsage)}% {Sensor(lhm.CpuTemp)}° {Sensor(lhm.CpuClock)} MHz {Sensor(lhm.CpuPower)} W");
            Console.WriteLine($"LHM RAM: {Sensor(lhm.RamUsedGb)} / {Sensor(lhm.RamTotalGb)} GB {Sensor(lhm.RamUsagePct)}% {Sensor(lhm.RamTemp)}°");
            Console.WriteLine($"LHM GPU: {Sensor(lhm.GpuUsage)}% {Sensor(lhm.GpuTemp)}° hot {Sensor(lhm.GpuHotspot)}° mem {Sensor(lhm.GpuMemTemp)}° junction {Sensor(lhm.GpuMemJunctionTemp)}° {Sensor(lhm.GpuClock)} MHz {Sensor(lhm.GpuPower)} W VRAM {Sensor(lhm.GpuVramUsedGb)} / {Sensor(lhm.GpuVramTotalGb)} GB");
            Console.WriteLine($"LHM drives: SSD composite {Sensor(lhm.SsdCompTemp)}° #1 {Sensor(lhm.SsdTemp1)}° HDD {Sensor(lhm.HddTemp)}°");
        }
        Lhm.Close();
        return 0;
    }

    static string Sensor(double? value, string format = "0") =>
        value.HasValue ? value.Value.ToString(format, System.Globalization.CultureInfo.InvariantCulture) : "n/a";

    public static string DataPath(string name) => Path.Combine(DataDir, name);
    public static string AppPath(string name) => Path.Combine(AppDir, name);
}

enum SensorTarget
{
    CpuUsage, CpuTemp, CpuClock, CpuPower,
    RamUsedGb, RamTotalGb, RamUsagePct, RamAvailableGb, RamTemp,
    GpuUsage, GpuTemp, GpuHotspot, GpuMemTemp, GpuMemJunctionTemp, GpuClock, GpuPower,
    GpuVramUsedGb, GpuVramProcessGb, GpuVramTotalGb,
    SsdCompTemp, SsdTemp1, HddTemp,
    FpsAvg, FpsLow1, FpsLow01
}

enum SensorAggregation { Max, Replace }

sealed class SensorMappingRule
{
    public SensorTarget Target { get; set; }
    public string? SourceId { get; set; }
    [JsonIgnore] public uint? ParsedSourceId { get; set; }
    public string[] NameContainsAny { get; set; } = [];
    public string[] NameContainsAll { get; set; } = [];
    public string[] NameEqualsAny { get; set; } = [];
    public string[] UnitContainsAny { get; set; } = [];
    public string[] UnitEqualsAny { get; set; } = [];
    public string[] ExcludeNameContains { get; set; } = [];
    public string[] HardwareTypes { get; set; } = [];
    public string[] SensorTypes { get; set; } = [];
    public string[] HardwareNameContainsAny { get; set; } = [];
    public string[] HardwareIdContainsAny { get; set; } = [];
    public string[] ExcludeHardwareNameContains { get; set; } = [];
    public double Scale { get; set; } = 1;
    public double? MinimumValue { get; set; }
    public SensorAggregation Aggregation { get; set; } = SensorAggregation.Max;
}

sealed class RtssMapping
{
    public string SharedMemoryName { get; set; } = "";
    public string Signature { get; set; } = "";
    [JsonIgnore] public uint ParsedSignature { get; set; }
    public string MinimumVersion { get; set; } = "";
    [JsonIgnore] public uint ParsedMinimumVersion { get; set; }
    public int HeaderMinimumSize { get; set; }
    public int SignatureOffset { get; set; }
    public int VersionOffset { get; set; }
    public int EntrySizeOffset { get; set; }
    public int EntriesOffsetOffset { get; set; }
    public int EntryCountOffset { get; set; }
    public int EntryMinimumSize { get; set; }
    public int PidOffset { get; set; }
    public int Time0Offset { get; set; }
    public int Time1Offset { get; set; }
    public int FramesOffset { get; set; }
    public int MaximumEntries { get; set; }
    public int MaximumEntryAgeMs { get; set; }
}

sealed class AfterburnerMapping
{
    public string SharedMemoryName { get; set; } = "";
    public string Signature { get; set; } = "";
    [JsonIgnore] public uint ParsedSignature { get; set; }
    public string MinimumVersion { get; set; } = "";
    [JsonIgnore] public uint ParsedMinimumVersion { get; set; }
    public int HeaderMinimumSize { get; set; }
    public int SignatureOffset { get; set; }
    public int VersionOffset { get; set; }
    public int HeaderSizeOffset { get; set; }
    public int EntryCountOffset { get; set; }
    public int EntrySizeOffset { get; set; }
    public int GpuCountOffset { get; set; }
    public int GpuEntrySizeOffset { get; set; }
    public int SensorEntryMinimumSize { get; set; }
    public int MaximumSensorEntries { get; set; }
    public int NameOffset { get; set; }
    public int NameLength { get; set; }
    public int UnitOffset { get; set; }
    public int UnitLength { get; set; }
    public int ValueOffset { get; set; }
    public int GpuOffset { get; set; }
    public int SourceIdOffset { get; set; }
    public int GpuMemoryOffset { get; set; }
    public int MaximumGpuCount { get; set; }
    public List<SensorMappingRule> SensorRules { get; set; } = [];
    public List<GpuMemoryFallback> GpuMemoryFallbacks { get; set; } = [];
}

sealed class GpuMemoryFallback
{
    public string AdapterContains { get; set; } = "";
    public double TotalGb { get; set; }
}

sealed class TelemetryMappingFile
{
    public RtssMapping Rtss { get; set; } = new();
    public AfterburnerMapping Afterburner { get; set; } = new();
    public List<SensorMappingRule> Lhm { get; set; } = [];
}

static class TelemetryMappings
{
    static TelemetryMappingFile? _mapping;
    public static TelemetryMappingFile Current =>
        _mapping ?? throw new InvalidOperationException("Telemetry mappings have not been loaded.");

    public static void Initialize()
    {
        var path = Program.AppPath("telemetry-mappings.json");
        var json = File.ReadAllText(path);
        _mapping = JsonSerializer.Deserialize<TelemetryMappingFile>(json, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() },
        }) ?? throw new InvalidDataException($"Telemetry mapping file is empty: {path}");
        if (_mapping.Rtss is null || _mapping.Afterburner is null || _mapping.Lhm is null ||
            _mapping.Afterburner.SensorRules is null || _mapping.Afterburner.GpuMemoryFallbacks is null)
            throw new InvalidDataException($"Required mapping sections are missing in {path}");
        Validate(_mapping, path);
    }

    static void Validate(TelemetryMappingFile mapping, string path)
    {
        static uint ParseHex(string value, string field, string path)
        {
            var digits = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? value[2..] : value;
            var style = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
                ? System.Globalization.NumberStyles.HexNumber
                : System.Globalization.NumberStyles.Integer;
            if (!uint.TryParse(digits, style, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
                throw new InvalidDataException($"Invalid {field} in telemetry mapping file: {path}");
            return parsed;
        }

        static void ValidateRules(IEnumerable<SensorMappingRule> rules, string provider, string path)
        {
            foreach (var rule in rules)
            {
                if (rule is null ||
                    rule.NameContainsAny is null || rule.NameContainsAll is null || rule.NameEqualsAny is null ||
                    rule.UnitContainsAny is null || rule.UnitEqualsAny is null || rule.ExcludeNameContains is null ||
                    rule.HardwareTypes is null || rule.SensorTypes is null || rule.HardwareNameContainsAny is null ||
                    rule.HardwareIdContainsAny is null || rule.ExcludeHardwareNameContains is null)
                    throw new InvalidDataException($"Incomplete {provider} rule in telemetry mapping file: {path}");

                if (!double.IsFinite(rule.Scale) || rule.Scale <= 0 ||
                    rule.MinimumValue is { } minimum && !double.IsFinite(minimum))
                    throw new InvalidDataException($"Invalid scale or minimum value for {provider} {rule.Target} in {path}");
                if (rule.SourceId is not null)
                    rule.ParsedSourceId = ParseHex(rule.SourceId, $"{provider} source ID", path);
                if (rule.ParsedSourceId is null &&
                    rule.NameContainsAny.Length + rule.NameContainsAll.Length + rule.NameEqualsAny.Length +
                    rule.HardwareTypes.Length + rule.SensorTypes.Length + rule.HardwareNameContainsAny.Length +
                    rule.HardwareIdContainsAny.Length == 0)
                    throw new InvalidDataException($"Unmatched {provider} rule for {rule.Target} in {path}");
            }
        }

        static bool Fits(int offset, int width, int limit) =>
            offset >= 0 && width > 0 && (long)offset + width <= limit;

        if (string.IsNullOrWhiteSpace(mapping.Rtss.SharedMemoryName) ||
            string.IsNullOrWhiteSpace(mapping.Afterburner.SharedMemoryName))
            throw new InvalidDataException($"RTSS or Afterburner shared-memory name is missing in {path}");

        mapping.Rtss.ParsedSignature = ParseHex(mapping.Rtss.Signature, "RTSS signature", path);
        mapping.Rtss.ParsedMinimumVersion = ParseHex(mapping.Rtss.MinimumVersion, "RTSS minimum version", path);
        mapping.Afterburner.ParsedSignature = ParseHex(mapping.Afterburner.Signature, "Afterburner signature", path);
        mapping.Afterburner.ParsedMinimumVersion = ParseHex(mapping.Afterburner.MinimumVersion, "Afterburner minimum version", path);

        if (mapping.Rtss.HeaderMinimumSize < 20 || mapping.Rtss.EntryMinimumSize <= 0 ||
            mapping.Rtss.MaximumEntries <= 0 || mapping.Rtss.MaximumEntryAgeMs <= 0 ||
            mapping.Afterburner.HeaderMinimumSize < 32 || mapping.Afterburner.SensorEntryMinimumSize <= 0 ||
            mapping.Afterburner.MaximumSensorEntries <= 0 || mapping.Afterburner.MaximumGpuCount <= 0 ||
            mapping.Afterburner.NameLength <= 0 || mapping.Afterburner.UnitLength <= 0 ||
            mapping.Afterburner.GpuMemoryOffset < 0)
            throw new InvalidDataException($"Invalid shared-memory layout in telemetry mapping file: {path}");

        var rtss = mapping.Rtss;
        if (!Fits(rtss.SignatureOffset, 4, rtss.HeaderMinimumSize) ||
            !Fits(rtss.VersionOffset, 4, rtss.HeaderMinimumSize) ||
            !Fits(rtss.EntrySizeOffset, 4, rtss.HeaderMinimumSize) ||
            !Fits(rtss.EntriesOffsetOffset, 4, rtss.HeaderMinimumSize) ||
            !Fits(rtss.EntryCountOffset, 4, rtss.HeaderMinimumSize) ||
            !Fits(rtss.PidOffset, 4, rtss.EntryMinimumSize) ||
            !Fits(rtss.Time0Offset, 4, rtss.EntryMinimumSize) ||
            !Fits(rtss.Time1Offset, 4, rtss.EntryMinimumSize) ||
            !Fits(rtss.FramesOffset, 4, rtss.EntryMinimumSize))
            throw new InvalidDataException($"Invalid RTSS offsets in telemetry mapping file: {path}");

        var afterburner = mapping.Afterburner;
        if (!Fits(afterburner.SignatureOffset, 4, afterburner.HeaderMinimumSize) ||
            !Fits(afterburner.VersionOffset, 4, afterburner.HeaderMinimumSize) ||
            !Fits(afterburner.HeaderSizeOffset, 4, afterburner.HeaderMinimumSize) ||
            !Fits(afterburner.EntryCountOffset, 4, afterburner.HeaderMinimumSize) ||
            !Fits(afterburner.EntrySizeOffset, 4, afterburner.HeaderMinimumSize) ||
            !Fits(afterburner.GpuCountOffset, 4, afterburner.HeaderMinimumSize) ||
            !Fits(afterburner.GpuEntrySizeOffset, 4, afterburner.HeaderMinimumSize) ||
            !Fits(afterburner.NameOffset, afterburner.NameLength, afterburner.SensorEntryMinimumSize) ||
            !Fits(afterburner.UnitOffset, afterburner.UnitLength, afterburner.SensorEntryMinimumSize) ||
            !Fits(afterburner.ValueOffset, 4, afterburner.SensorEntryMinimumSize) ||
            !Fits(afterburner.GpuOffset, 4, afterburner.SensorEntryMinimumSize) ||
            !Fits(afterburner.SourceIdOffset, 4, afterburner.SensorEntryMinimumSize))
            throw new InvalidDataException($"Invalid Afterburner offsets in telemetry mapping file: {path}");

        if (afterburner.GpuMemoryFallbacks.Any(x =>
                string.IsNullOrWhiteSpace(x.AdapterContains) || !double.IsFinite(x.TotalGb) || x.TotalGb <= 0))
            throw new InvalidDataException($"Invalid GPU-memory fallback in telemetry mapping file: {path}");

        ValidateRules(mapping.Afterburner.SensorRules, "Afterburner", path);
        ValidateRules(mapping.Lhm, "LHM", path);
    }

    public static bool MatchesAfterburner(SensorMappingRule rule, uint sourceId, string name, string units)
    {
        if (rule.ParsedSourceId.HasValue && rule.ParsedSourceId.Value != sourceId) return false;
        return MatchesText(rule, name, units);
    }

    public static bool MatchesLhm(SensorMappingRule rule, IHardware hardware, ISensor sensor)
    {
        if (rule.HardwareTypes.Length > 0 &&
            !rule.HardwareTypes.Contains(hardware.HardwareType.ToString(), StringComparer.OrdinalIgnoreCase))
            return false;
        if (rule.SensorTypes.Length > 0 &&
            !rule.SensorTypes.Contains(sensor.SensorType.ToString(), StringComparer.OrdinalIgnoreCase))
            return false;
        var hardwareName = hardware.Name.ToLowerInvariant();
        var hardwareId = hardware.Identifier.ToString().ToLowerInvariant();
        if (rule.HardwareNameContainsAny.Length > 0 &&
            !rule.HardwareNameContainsAny.Any(x => hardwareName.Contains(x, StringComparison.OrdinalIgnoreCase)))
            return false;
        if (rule.HardwareIdContainsAny.Length > 0 &&
            !rule.HardwareIdContainsAny.Any(x => hardwareId.Contains(x, StringComparison.OrdinalIgnoreCase)))
            return false;
        if (rule.ExcludeHardwareNameContains.Any(x => hardwareName.Contains(x, StringComparison.OrdinalIgnoreCase)))
            return false;
        return MatchesText(rule, sensor.Name.ToLowerInvariant(), "");
    }

    static bool MatchesText(SensorMappingRule rule, string name, string units)
    {
        if (rule.NameEqualsAny.Length > 0 &&
            !rule.NameEqualsAny.Any(x => name.Equals(x, StringComparison.OrdinalIgnoreCase)))
            return false;
        if (rule.NameContainsAny.Length > 0 &&
            !rule.NameContainsAny.Any(x => name.Contains(x, StringComparison.OrdinalIgnoreCase)))
            return false;
        if (rule.NameContainsAll.Any(x => !name.Contains(x, StringComparison.OrdinalIgnoreCase)))
            return false;
        if (rule.ExcludeNameContains.Any(x => name.Contains(x, StringComparison.OrdinalIgnoreCase)))
            return false;
        if (rule.UnitContainsAny.Length > 0 &&
            !rule.UnitContainsAny.Any(x => units.Contains(x, StringComparison.OrdinalIgnoreCase)))
            return false;
        if (rule.UnitEqualsAny.Length > 0 &&
            !rule.UnitEqualsAny.Contains(units, StringComparer.OrdinalIgnoreCase))
            return false;
        return true;
    }
}

sealed class MetricValues
{
    readonly Dictionary<SensorTarget, double> _values = [];

    public void Add(SensorMappingRule rule, double raw)
    {
        if (!double.IsFinite(raw) || rule.MinimumValue.HasValue && raw < rule.MinimumValue.Value) return;
        var value = raw * rule.Scale;
        if (!double.IsFinite(value)) return;
        if (!_values.TryGetValue(rule.Target, out var existing) || rule.Aggregation == SensorAggregation.Replace)
            _values[rule.Target] = value;
        else
            _values[rule.Target] = Math.Max(existing, value);
    }

    public double? Get(SensorTarget target) => _values.TryGetValue(target, out var value) ? value : null;

    public void Set(SensorTarget target, double value) => _values[target] = value;

    public void SetMax(SensorTarget target, double value)
    {
        if (!_values.TryGetValue(target, out var existing) || value > existing)
            _values[target] = value;
    }

    public void ClearGpu()
    {
        _values.Remove(SensorTarget.GpuUsage);
        _values.Remove(SensorTarget.GpuTemp);
        _values.Remove(SensorTarget.GpuHotspot);
        _values.Remove(SensorTarget.GpuMemTemp);
        _values.Remove(SensorTarget.GpuMemJunctionTemp);
        _values.Remove(SensorTarget.GpuClock);
        _values.Remove(SensorTarget.GpuPower);
        _values.Remove(SensorTarget.GpuVramUsedGb);
        _values.Remove(SensorTarget.GpuVramTotalGb);
    }

    public void CopyTo(Afterburner.Sensors sensors)
    {
        sensors.CpuUsage = Get(SensorTarget.CpuUsage);
        sensors.CpuTemp = Get(SensorTarget.CpuTemp);
        sensors.CpuClock = Get(SensorTarget.CpuClock);
        sensors.CpuPower = Get(SensorTarget.CpuPower);
        sensors.RamUsedGb = Get(SensorTarget.RamUsedGb);
        sensors.GpuVramTotalGb = Get(SensorTarget.GpuVramTotalGb);
        sensors.RamTemp = Get(SensorTarget.RamTemp);
        sensors.GpuUsage = Get(SensorTarget.GpuUsage);
        sensors.GpuTemp = Get(SensorTarget.GpuTemp);
        sensors.GpuHotspot = Get(SensorTarget.GpuHotspot);
        sensors.GpuMemTemp = Get(SensorTarget.GpuMemTemp);
        sensors.GpuMemJunctionTemp = Get(SensorTarget.GpuMemJunctionTemp);
        sensors.GpuClock = Get(SensorTarget.GpuClock);
        sensors.GpuPower = Get(SensorTarget.GpuPower);
        sensors.GpuVramUsedGb = Get(SensorTarget.GpuVramUsedGb);
        sensors.GpuVramProcessGb = Get(SensorTarget.GpuVramProcessGb);
        sensors.SsdCompTemp = Get(SensorTarget.SsdCompTemp);
        sensors.SsdTemp1 = Get(SensorTarget.SsdTemp1);
        sensors.HddTemp = Get(SensorTarget.HddTemp);
        sensors.FpsAvg = Get(SensorTarget.FpsAvg);
        sensors.FpsLow1 = Get(SensorTarget.FpsLow1);
        sensors.FpsLow01 = Get(SensorTarget.FpsLow01);
    }

    public void CopyTo(Lhm.Sensors sensors)
    {
        sensors.CpuUsage = Get(SensorTarget.CpuUsage);
        sensors.CpuTemp = Get(SensorTarget.CpuTemp);
        sensors.CpuClock = Get(SensorTarget.CpuClock);
        sensors.CpuPower = Get(SensorTarget.CpuPower);
        sensors.RamUsedGb = Get(SensorTarget.RamUsedGb);
        sensors.RamTotalGb = Get(SensorTarget.RamTotalGb);
        sensors.RamUsagePct = Get(SensorTarget.RamUsagePct);
        sensors.RamAvailableGb = Get(SensorTarget.RamAvailableGb);
        sensors.RamTemp = Get(SensorTarget.RamTemp);
        sensors.GpuUsage = Get(SensorTarget.GpuUsage);
        sensors.GpuTemp = Get(SensorTarget.GpuTemp);
        sensors.GpuHotspot = Get(SensorTarget.GpuHotspot);
        sensors.GpuMemTemp = Get(SensorTarget.GpuMemTemp);
        sensors.GpuMemJunctionTemp = Get(SensorTarget.GpuMemJunctionTemp);
        sensors.GpuClock = Get(SensorTarget.GpuClock);
        sensors.GpuPower = Get(SensorTarget.GpuPower);
        sensors.GpuVramUsedGb = Get(SensorTarget.GpuVramUsedGb);
        sensors.GpuVramTotalGb = Get(SensorTarget.GpuVramTotalGb);
        sensors.SsdCompTemp = Get(SensorTarget.SsdCompTemp);
        sensors.SsdTemp1 = Get(SensorTarget.SsdTemp1);
        sensors.HddTemp = Get(SensorTarget.HddTemp);
    }
}

// -------------------------------------------------------------------------------- RTSS and Afterburner shared memory
static class Rtss
{
    static string? _lastIssue;
    public static string? LastIssue => _lastIssue;

    public readonly record struct FrameStat(uint Pid, uint Time0, uint Time1, uint Frames, double Fps, double FrameMs);

    public static Dictionary<uint, FrameStat> Read()
    {
        var layout = TelemetryMappings.Current.Rtss;
        try
        {
            using var map = MemoryMappedFile.OpenExisting(layout.SharedMemoryName, MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            long capacity = view.Capacity;
            if (capacity < layout.HeaderMinimumSize) return Invalid("RTSS shared memory header is truncated.");

            uint signature = view.ReadUInt32(layout.SignatureOffset);
            uint version = view.ReadUInt32(layout.VersionOffset);
            uint entrySize = view.ReadUInt32(layout.EntrySizeOffset);
            uint entriesOffset = view.ReadUInt32(layout.EntriesOffsetOffset);
            uint entryCount = view.ReadUInt32(layout.EntryCountOffset);
            if (signature != layout.ParsedSignature || version < layout.ParsedMinimumVersion ||
                entrySize < layout.EntryMinimumSize || entryCount > layout.MaximumEntries ||
                entriesOffset > capacity)
                return Invalid("RTSS shared memory header is invalid or unsupported.");

            var result = new Dictionary<uint, FrameStat>();
            for (uint i = 0; i < entryCount; i++)
            {
                long offset = entriesOffset + (long)i * entrySize;
                if (offset < 0 || offset + layout.EntryMinimumSize > capacity) break;
                uint pid = view.ReadUInt32(offset + layout.PidOffset);
                uint time0 = view.ReadUInt32(offset + layout.Time0Offset);
                uint time1 = view.ReadUInt32(offset + layout.Time1Offset);
                uint frames = view.ReadUInt32(offset + layout.FramesOffset);
                uint elapsed = unchecked(time1 - time0);
                uint age = unchecked((uint)Environment.TickCount - time1);
                if (pid == 0 || frames == 0 || elapsed == 0 || age > layout.MaximumEntryAgeMs) continue;

                double frameMs = elapsed / (double)frames;
                double fps = frames * 1000.0 / elapsed;
                result[pid] = new FrameStat(pid, time0, time1, frames, fps, frameMs);
            }

            Report(null);
            return result;
        }
        catch (FileNotFoundException)
        {
            Report("RTSS shared memory is unavailable; start RivaTuner Statistics Server.");
            return [];
        }
        catch (UnauthorizedAccessException ex)
        {
            Report("RTSS shared memory access failed: " + ex.Message);
            return [];
        }
        catch (IOException ex)
        {
            Report("RTSS shared memory read failed: " + ex.Message);
            return [];
        }
    }

    static Dictionary<uint, FrameStat> Invalid(string message)
    {
        Report(message);
        return [];
    }

    static void Report(string? issue)
    {
        if (issue == _lastIssue) return;
        _lastIssue = issue;
        Program.Log(issue ?? "RTSS shared memory connected.");
    }
}

static class Afterburner
{
    static string? _lastIssue;
    public static string? LastIssue => _lastIssue;

    public sealed class Sensors
    {
        public bool Available { get; set; }
        public double? CpuUsage { get; set; }
        public double? CpuTemp { get; set; }
        public double? CpuClock { get; set; }
        public double? CpuPower { get; set; }
        public double? RamUsedGb { get; set; }
        public double? RamTemp { get; set; }
        public double? GpuUsage { get; set; }
        public double? GpuTemp { get; set; }
        public double? GpuHotspot { get; set; }
        public double? GpuMemTemp { get; set; }
        public double? GpuMemJunctionTemp { get; set; }
        public double? GpuClock { get; set; }
        public double? GpuPower { get; set; }
        public double? GpuVramUsedGb { get; set; }
        public double? GpuVramProcessGb { get; set; }
        public double? GpuVramTotalGb { get; set; }
        public double? SsdCompTemp { get; set; }
        public double? SsdTemp1 { get; set; }
        public double? HddTemp { get; set; }
        public double? FpsAvg { get; set; }
        public double? FpsLow1 { get; set; }
        public double? FpsLow01 { get; set; }
    }

    public static Sensors Read()
    {
        var layout = TelemetryMappings.Current.Afterburner;
        try
        {
            using var map = MemoryMappedFile.OpenExisting(layout.SharedMemoryName, MemoryMappedFileRights.Read);
            using var view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
            long capacity = view.Capacity;
            if (capacity < layout.HeaderMinimumSize) return Invalid("Afterburner shared memory header is truncated.");

            uint signature = view.ReadUInt32(layout.SignatureOffset);
            uint version = view.ReadUInt32(layout.VersionOffset);
            uint headerSize = view.ReadUInt32(layout.HeaderSizeOffset);
            uint entryCount = view.ReadUInt32(layout.EntryCountOffset);
            uint entrySize = view.ReadUInt32(layout.EntrySizeOffset);
            uint gpuCount = view.ReadUInt32(layout.GpuCountOffset);
            uint gpuEntrySize = view.ReadUInt32(layout.GpuEntrySizeOffset);
            if (signature != layout.ParsedSignature || version < layout.ParsedMinimumVersion ||
                headerSize < layout.HeaderMinimumSize || entrySize < layout.SensorEntryMinimumSize ||
                entryCount > layout.MaximumSensorEntries || headerSize + (long)entryCount * entrySize > capacity)
                return Invalid("Afterburner shared memory header is invalid or unsupported.");

            var sensors = new Sensors { Available = true };
            var metrics = new MetricValues();
            ReadGpuMemory(view, capacity, headerSize, entryCount, entrySize, gpuCount, gpuEntrySize, layout, metrics);

            for (uint i = 0; i < entryCount; i++)
            {
                long offset = headerSize + (long)i * entrySize;
                string name = ReadAscii(view, offset + layout.NameOffset, layout.NameLength).ToLowerInvariant();
                string units = ReadAscii(view, offset + layout.UnitOffset, layout.UnitLength).ToLowerInvariant();
                float raw = view.ReadSingle(offset + layout.ValueOffset);
                if (!float.IsFinite(raw) || raw == float.MaxValue) continue;
                uint gpu = view.ReadUInt32(offset + layout.GpuOffset);
                uint sourceId = view.ReadUInt32(offset + layout.SourceIdOffset);
                if (gpu != uint.MaxValue && gpu != 0) continue;
                foreach (var rule in layout.SensorRules)
                    if (TelemetryMappings.MatchesAfterburner(rule, sourceId, name, units))
                        metrics.Add(rule, raw);
            }

            metrics.CopyTo(sensors);
            Report(null);
            return sensors;
        }
        catch (FileNotFoundException)
        {
            Report("Afterburner shared memory is unavailable; start MSI Afterburner.");
            return new Sensors();
        }
        catch (UnauthorizedAccessException ex)
        {
            Report("Afterburner shared memory access failed: " + ex.Message);
            return new Sensors();
        }
        catch (IOException ex)
        {
            Report("Afterburner shared memory read failed: " + ex.Message);
            return new Sensors();
        }
    }

    static Sensors Invalid(string message)
    {
        Report(message);
        return new Sensors();
    }

    static void ReadGpuMemory(MemoryMappedViewAccessor view, long capacity, uint headerSize, uint entryCount,
        uint entrySize, uint gpuCount, uint gpuEntrySize, AfterburnerMapping layout, MetricValues metrics)
    {
        if (gpuEntrySize < layout.GpuMemoryOffset + 4) return;
        long start = headerSize + (long)entryCount * entrySize;
        if (gpuCount > layout.MaximumGpuCount || start + (long)gpuCount * gpuEntrySize > capacity) return;
        for (uint i = 0; i < gpuCount; i++)
        {
            long offset = start + (long)i * gpuEntrySize;
            uint kb = view.ReadUInt32(offset + layout.GpuMemoryOffset);
            if (kb > 0)
                metrics.SetMax(SensorTarget.GpuVramTotalGb, kb / 1024.0 / 1024.0);
            else
            {
                var adapterId = ReadAscii(view, offset, layout.NameLength);
                foreach (var fallback in layout.GpuMemoryFallbacks)
                    if (adapterId.Contains(fallback.AdapterContains, StringComparison.OrdinalIgnoreCase))
                        metrics.SetMax(SensorTarget.GpuVramTotalGb, fallback.TotalGb);
            }
        }
    }

    static string ReadAscii(MemoryMappedViewAccessor view, long offset, int size)
    {
        var bytes = new byte[size];
        view.ReadArray(offset, bytes, 0, size);
        int end = Array.IndexOf(bytes, (byte)0);
        return Encoding.ASCII.GetString(bytes, 0, end < 0 ? bytes.Length : end);
    }

    static void Report(string? issue)
    {
        if (issue == _lastIssue) return;
        _lastIssue = issue;
        Program.Log(issue ?? "Afterburner shared memory connected.");
    }

    public static async Task PushAsync(HttpClient http, Sensors sensors)
    {
        var payload = JsonSerializer.Serialize(new
        {
            available = sensors.Available,
            cpuUsage = sensors.CpuUsage,
            cpuTemp = sensors.CpuTemp,
            cpuClock = sensors.CpuClock,
            cpuPower = sensors.CpuPower,
            ramUsedGb = sensors.RamUsedGb,
            ramTemp = sensors.RamTemp,
            gpuUsage = sensors.GpuUsage,
            gpuTemp = sensors.GpuTemp,
            gpuHotspot = sensors.GpuHotspot,
            gpuMemTemp = sensors.GpuMemTemp,
            gpuMemJunctionTemp = sensors.GpuMemJunctionTemp,
            gpuClock = sensors.GpuClock,
            gpuPower = sensors.GpuPower,
            gpuVramUsedGb = sensors.GpuVramUsedGb,
            gpuVramProcessGb = sensors.GpuVramProcessGb,
            gpuVramTotalGb = sensors.GpuVramTotalGb,
            ssdCompTemp = sensors.SsdCompTemp,
            ssdTemp1 = sensors.SsdTemp1,
            hddTemp = sensors.HddTemp,
        });
        using var content = new StringContent(payload, Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        try
        {
            using var response = await http.PostAsync("api/push/afterburner?ttl=15", content);
            if (!response.IsSuccessStatusCode)
                Program.Log($"Afterburner push failed: {(int)response.StatusCode}");
        }
        catch (Exception ex)
        {
            Program.Log("Afterburner push error: " + ex.Message);
        }
    }
}

static class Lhm
{
    static readonly Computer _computer = new()
    {
        IsCpuEnabled = true,
        IsGpuEnabled = true,
        IsMemoryEnabled = true,
        IsMotherboardEnabled = true,
        IsStorageEnabled = true,
    };
    static bool _opened;
    static string? _lastIssue;
    public static string? LastIssue => _lastIssue;

    public sealed class Sensors
    {
        public bool Available { get; set; }
        public double? CpuUsage { get; set; }
        public double? CpuTemp { get; set; }
        public double? CpuClock { get; set; }
        public double? CpuPower { get; set; }
        public double? RamUsedGb { get; set; }
        public double? RamTotalGb { get; set; }
        public double? RamUsagePct { get; set; }
        public double? RamAvailableGb { get; set; }
        public double? RamTemp { get; set; }
        public double? GpuUsage { get; set; }
        public double? GpuTemp { get; set; }
        public double? GpuHotspot { get; set; }
        public double? GpuMemTemp { get; set; }
        public double? GpuMemJunctionTemp { get; set; }
        public double? GpuClock { get; set; }
        public double? GpuPower { get; set; }
        public double? GpuVramUsedGb { get; set; }
        public double? GpuVramTotalGb { get; set; }
        public double? SsdCompTemp { get; set; }
        public double? SsdTemp1 { get; set; }
        public double? HddTemp { get; set; }
        public int GpuPriority { get; set; }
    }

    public static Sensors Read()
    {
        var sensors = new Sensors();
        try
        {
            if (!_opened)
            {
                _computer.Open();
                _opened = true;
            }

            var issues = new List<string>();
            var metrics = new MetricValues();
            foreach (var hardware in _computer.Hardware)
                ReadHardware(hardware, sensors, metrics, issues);
            var ramUsed = metrics.Get(SensorTarget.RamUsedGb);
            var ramAvailable = metrics.Get(SensorTarget.RamAvailableGb);
            if (!metrics.Get(SensorTarget.RamTotalGb).HasValue && ramUsed.HasValue && ramAvailable.HasValue)
                metrics.Set(SensorTarget.RamTotalGb, ramUsed.Value + ramAvailable.Value);
            metrics.CopyTo(sensors);
            sensors.Available = _computer.Hardware.Count > 0;
            Report(!sensors.Available
                ? "LibreHardwareMonitor found no supported hardware."
                : issues.Count == 0 ? null : "LHM sensor read issue: " + string.Join("; ", issues.Take(3)));
        }
        catch (Exception ex)
        {
            Report("LibreHardwareMonitor is unavailable: " + ex.Message);
        }
        return sensors;
    }

    static void ReadHardware(IHardware hardware, Sensors sensors, MetricValues metrics, List<string> issues)
    {
        try { hardware.Update(); }
        catch (Exception ex) { issues.Add(hardware.Name + ": " + ex.Message); }

        var type = hardware.HardwareType;
        bool isCpu = type == HardwareType.Cpu;
        bool isGpu = type is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;
        int gpuPriority = type is HardwareType.GpuNvidia or HardwareType.GpuAmd ? 2 : type == HardwareType.GpuIntel ? 1 : 0;
        if (isGpu && gpuPriority > sensors.GpuPriority)
        {
            sensors.GpuPriority = gpuPriority;
            metrics.ClearGpu();
        }
        bool useGpu = isGpu && gpuPriority == sensors.GpuPriority;

        foreach (var sensor in hardware.Sensors)
        {
            if (sensor.Value is not float raw || !float.IsFinite(raw)) continue;
            if (isGpu && !useGpu) continue;
            foreach (var rule in TelemetryMappings.Current.Lhm)
                if (TelemetryMappings.MatchesLhm(rule, hardware, sensor))
                    metrics.Add(rule, raw);
        }

        foreach (var child in hardware.SubHardware)
            ReadHardware(child, sensors, metrics, issues);
    }

    static void Report(string? issue)
    {
        if (issue == _lastIssue) return;
        _lastIssue = issue;
        Program.Log(issue ?? "LibreHardwareMonitor connected.");
    }

    public static async Task PushAsync(HttpClient http, Sensors sensors)
    {
        var payload = JsonSerializer.Serialize(new
        {
            available = sensors.Available,
            cpuUsage = sensors.CpuUsage,
            cpuTemp = sensors.CpuTemp,
            cpuClock = sensors.CpuClock,
            cpuPower = sensors.CpuPower,
            ramUsedGb = sensors.RamUsedGb,
            ramTotalGb = sensors.RamTotalGb,
            ramUsagePct = sensors.RamUsagePct,
            ramTemp = sensors.RamTemp,
            gpuUsage = sensors.GpuUsage,
            gpuTemp = sensors.GpuTemp,
            gpuHotspot = sensors.GpuHotspot,
            gpuMemTemp = sensors.GpuMemTemp,
            gpuMemJunctionTemp = sensors.GpuMemJunctionTemp,
            gpuClock = sensors.GpuClock,
            gpuPower = sensors.GpuPower,
            gpuVramUsedGb = sensors.GpuVramUsedGb,
            gpuVramTotalGb = sensors.GpuVramTotalGb,
            ssdCompTemp = sensors.SsdCompTemp,
            ssdTemp1 = sensors.SsdTemp1,
            hddTemp = sensors.HddTemp,
        });
        using var content = new StringContent(payload, Encoding.UTF8);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        try
        {
            using var response = await http.PostAsync("api/push/lhm?ttl=15", content);
            if (!response.IsSuccessStatusCode)
                Program.Log($"LHM push failed: {(int)response.StatusCode}");
        }
        catch (Exception ex)
        {
            Program.Log("LHM push error: " + ex.Message);
        }
    }

    public static void Close()
    {
        if (!_opened) return;
        _computer.Close();
        _opened = false;
    }
}

// ------------------------------------------------------------------------------------------------ game and session
sealed class GameInfo
{
    public int Pid;
    public string Exe = "", Path = "", Name = "", Store = "PC";
    public string? AppId, Img, Icon;
    public long? SteamMin;
    public DateTime Start;
    public Process? Proc;
}

sealed record Session(string n, string exe, string? appid, string store, long start, long end, int sec, double avg, double low1, string? img);

sealed class Tracker(int port)
{
    readonly HttpClient _http = new() { BaseAddress = new Uri($"http://127.0.0.1:{port}/"), Timeout = TimeSpan.FromSeconds(3) };
    readonly Dictionary<int, (string path, bool lib, string exe)> _procCache = [];
    readonly HashSet<string> _ignore = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _include = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> _folders = []; // folders.txt: everything inside counts as a game (lower case, ending in \)
    List<Session> _hist = [];
    GameInfo? _game;
    // session statistics
    readonly List<int> _fpsHist = [];
    long _frames; double _frameSecs; double _maxFps; double _minFps = double.MaxValue;
    uint _lastRtssEnd; double _sessionLow1;
    TimeSpan _lastCpu; DateTime _lastCpuAt;
    double _cpuPct; double _ramGb;
    DateTime _lastIdlePush = DateTime.MinValue, _lastPlayingPush = DateTime.MinValue, _lastSave = DateTime.MinValue;
    int _idleCount;
    public static string? Forced;
    double _holdFps; bool _held;

    const string WallpaperEngineAppId = "431960";

    static readonly string[] BuiltInIgnore =
    [
        "explorer", "dwm", "chrome", "msedge", "firefox", "brave", "opera", "opera_gx", "vivaldi", "arc", "discord", "teams", "ms-teams",
        "olk", "outlook", "code", "devenv", "claude", "wallpaper32", "wallpaper64", "wallpaperservice32", "webwallpaper32", "ui32",
        "wallpaperservice64", "webwallpaper64", "edgewallpaper64", "wallpaperui",
        "vlc", "mpc-hc64", "mpc-be64", "potplayermini64", "spotify", "deezer", "obs64", "steamwebhelper", "steam", "epicgameslauncher",
        "epicwebhelper", "battle.net", "eadesktop", "eabackgroundservice", "upc", "galaxyclient", "xboxpcapp", "gamingservices",
        "powerpnt", "mstsc", "msrdc", "applicationframehost", "searchhost", "startmenuexperiencehost", "shellexperiencehost",
        "textinputhost", "lockapp", "logioptionsplus_agent", "nvidia app", "nvcontainer", "phoneboxagent", "phoneboxgamestab", "taskbarhero",
        "virtualdesktop.streamer", "virtualdesktop.service", "ovrserver_x64", "oculusclient", "vrserver", "vrcompositor", "vrmonitor",
        "perplexity", "whatsapp", "whatsapp.root", "telegram", "windowsterminal", "powershell", "cmd", "bluestacksservices", "video.ui", "photos",
    ];

    // usual game folders on any drive; Microsoft Store apps (WindowsApps) only count when the Store catalog says ProductKind = Game
    static readonly string[] GameFolders =
    [
        @"\steamapps\common\", @"\epic games\", @"\xboxgames\", @"\gog galaxy\games\", @"\gog games\", @"\ubisoft game launcher\games\",
        @"\ea games\", @"\riot games\", @"\battle.net\", @"\games\", @"\jogos\",
    ];

    public void Stop()
    {
        try { if (_game != null) EndSession(DateTime.Now); } catch { }
        try { _http.DeleteAsync("api/push/playing").Wait(1500); } catch { }
        try { Lhm.Close(); } catch (Exception ex) { Program.Log("LHM shutdown error: " + ex.Message); }
    }

    public void Run()
    {
        LoadLists();
        LoadHistory();
        var next = DateTime.Now;
        while (true)
        {
            var sensors = Afterburner.Read();
            var lhm = Lhm.Read();
            _ = Afterburner.PushAsync(_http, sensors);
            _ = Lhm.PushAsync(_http, lhm);
            next = next.AddSeconds(1);
            var wait = next - DateTime.Now;
            if (wait > TimeSpan.Zero) Thread.Sleep(wait); else next = DateTime.Now;
            try { Tick(sensors); }
            catch (Exception ex) { Program.Log("error: " + ex); }
        }
    }

    /// <summary>The list files sit next to the bin folder; the Portuguese names (incluir / ignorar / pastas) work too.</summary>
    static IEnumerable<string> ReadList(params string[] names)
    {
        foreach (var dir in new[] { Program.AppPath(".."), Program.AppPath(".") })
            foreach (var name in names)
            {
                var p = Path.GetFullPath(Path.Combine(dir, name));
                if (!File.Exists(p)) continue;
                foreach (var line in File.ReadAllLines(p))
                {
                    var t = line.Split('#')[0].Trim().Trim('"');
                    if (t.Length > 0) yield return t;
                }
            }
    }

    void LoadLists()
    {
        foreach (var s in BuiltInIgnore) _ignore.Add(s);
        static string Exe(string t) => t.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? t[..^4] : t;
        foreach (var t in ReadList("ignore.txt", "ignorar.txt")) _ignore.Add(Exe(t));
        foreach (var t in ReadList("include.txt", "incluir.txt")) _include.Add(Exe(t));
        foreach (var s in _include) _ignore.Remove(s);
        foreach (var t in ReadList("folders.txt", "pastas.txt"))
        {
            if (t.Length < 2) continue;
            var f = t.ToLowerInvariant().Replace('/', '\\');
            _folders.Add(f.EndsWith('\\') ? f : f + "\\");
        }
        Program.Log($"lists: {_ignore.Count} ignored, {_include.Count} included, extra game folders: {string.Join(", ", _folders)}");
    }

    // ---- history (per Windows user, in %LOCALAPPDATA%\PhoneBoxGamesTab\history.json)
    void LoadHistory()
    {
        try
        {
            var p = Program.DataPath("history.json");
            if (File.Exists(p)) _hist = JsonSerializer.Deserialize<List<Session>>(File.ReadAllText(p)) ?? [];
            // the session that was running when the collector stopped
            var cur = Program.DataPath("current-session.json");
            if (File.Exists(cur))
            {
                var s = JsonSerializer.Deserialize<Session>(File.ReadAllText(cur));
                if (s != null && s.sec >= 60) _hist.Add(s);
                File.Delete(cur);
            }
            // programs added to the ignore list later leave the history too
            int before = _hist.Count;
            _hist.RemoveAll(s => _ignore.Contains(s.exe) || s.appid == WallpaperEngineAppId);
            if (before != _hist.Count) Program.Log($"history: removed {before - _hist.Count} sessions of ignored programs");
            SaveHistory();
        }
        catch (Exception ex) { Program.Log("history: " + ex.Message); }
    }

    void SaveHistory()
    {
        if (_hist.Count > 1000) _hist = _hist.Skip(_hist.Count - 1000).ToList();
        File.WriteAllText(Program.DataPath("history.json"), JsonSerializer.Serialize(_hist));
    }

    // ---- main loop
    void Tick(Afterburner.Sensors sensors)
    {
        var stats = Rtss.Read();
        var now = DateTime.Now;
        int fg = ForegroundPid(out IntPtr hwnd);
        if (sensors.FpsLow1.HasValue) _sessionLow1 = sensors.FpsLow1.Value;

        if (_game != null && (_game.Proc == null || _game.Proc.HasExited)) EndSession(now);

        // --force <exe>: locks on the busiest process with that name, in front or not
        if (Forced != null && _game == null)
        {
            foreach (var kv in stats.OrderByDescending(k => k.Value.Fps))
            {
                var (p, _, e) = Inspect((int)kv.Key);
                if (e.Equals(Forced, StringComparison.OrdinalIgnoreCase) && kv.Value.Fps >= 5) { StartSession((int)kv.Key, p, e, now); break; }
            }
        }

        // a new game in front?
        if (fg > 0 && fg != Environment.ProcessId && (_game == null || _game.Pid != fg) && stats.TryGetValue((uint)fg, out var fst) && fst.Fps >= 5)
        {
            var (path, lib, exe) = Inspect(fg);
            // Store package: the catalog decides (null = still asking; tried again next second).
            // With a game already open, only a library / include.txt game replaces it (any fullscreen window is not enough).
            bool? storeGame = null; bool packaged = false;
            if (!_include.Contains(exe) && PackageFamily(fg) is { } pfn) { packaged = true; storeGame = IsStoreGame(pfn); }
            bool candidate = packaged ? storeGame == true : (lib || _include.Contains(exe) || (_game == null && IsFullscreen(hwnd)));
            if (path != "" && !_ignore.Contains(exe) && !IsWallpaperEnginePath(path) && candidate)
            {
                if (_game != null) EndSession(now);
                StartSession(fg, path, exe, now);
            }
        }

        if (_game != null)
        {
            stats.TryGetValue((uint)_game.Pid, out var st);
            double fps = st.Fps;
            if (fps == 0 && _holdFps > 0 && !_held) { fps = _holdFps; _held = true; } else { _held = false; _holdFps = fps; }
            bool front = fg == _game.Pid;
            _fpsHist.Add((int)Math.Round(fps));
            if (_fpsHist.Count > 120) _fpsHist.RemoveAt(0);
            if (st.Frames > 0 && st.Time1 != _lastRtssEnd)
            {
                _lastRtssEnd = st.Time1;
                if (front && fps >= 1)
                {
                    _frames += st.Frames;
                    _frameSecs += unchecked(st.Time1 - st.Time0) / 1000.0;
                    if (fps > _maxFps) _maxFps = fps;
                    if (_frameSecs > 10 && fps < _minFps) _minFps = fps;
                }
            }
            UpdateProcess();

            double ft = st.FrameMs;
            double low1 = sensors.FpsLow1 ?? 0;
            double low01 = sensors.FpsLow01 ?? 0;
            double avg = _frameSecs > 0 ? _frames / _frameSecs : 0;
            if (sensors.FpsAvg.HasValue) avg = sensors.FpsAvg.Value;
            if (_game.AppId != null && SteamArt(_game.AppId) is { } art) _game.Img = art;
            FixCovers();
            int sec = (int)(now - _game.Start).TotalSeconds;
            Push("game", new
            {
                on = true,
                t = Ms(now),
                g = new { n = _game.Name, exe = _game.Exe, store = _game.Store, appid = _game.AppId, img = _game.Img, icon = _game.Icon, start = Ms(_game.Start), steamMin = _game.SteamMin },
                front,
                fps = Math.Round(fps, 0),
                ft = Math.Round(ft, 1),
                low1 = sensors.FpsLow1.HasValue ? Math.Round(low1, 0) : (double?)null,
                low01 = sensors.FpsLow01.HasValue ? Math.Round(low01, 0) : (double?)null,
                avg = Math.Round(avg, 0),
                sLow1 = sensors.FpsLow1.HasValue ? Math.Round(low1, 0) : 0,
                max = Math.Round(_maxFps, 0),
                min = _minFps == double.MaxValue ? 0 : Math.Round(_minFps, 0),
                api = "RTSS",
                hist = _fpsHist,
                cpu = Math.Round(_cpuPct, 0),
                ram = Math.Round(_ramGb, 2),
                sec,
                today = TodaySec(now) + sec,
                week = WeekTop(now, _game.Name, sec),
                recent = Recent(),
            }, ttl: 5);
            if ((now - _lastPlayingPush).TotalSeconds >= 5) { Push("playing", true, 15); _lastPlayingPush = now; }
            if ((now - _lastSave).TotalSeconds >= 60) { SaveCurrent(now); _lastSave = now; }
            if (Program.ConsoleOn) Program.Log($"{_game.Name}: {fps:0} fps ft {ft:0.0} ms, 1% {low1:0}, avg {avg:0}, {(front ? "front" : "background")}, cpu {_cpuPct:0}%");
        }
        else if ((now - _lastIdlePush).TotalSeconds >= 30 || _idleCount == 0)
        {
            _lastIdlePush = now; _idleCount++;
            FixCovers();
            Push("game", new
            {
                on = false,
                t = Ms(now),
                err = Rtss.LastIssue ?? Afterburner.LastIssue,
                today = TodaySec(now),
                week = WeekTop(now, null, 0),
                recent = Recent(),
                last = _hist.Count > 0 ? _hist[^1] : null,
            });
        }
    }

    static long Ms(DateTime d) => new DateTimeOffset(d).ToUnixTimeMilliseconds();

    int TodaySec(DateTime now)
    {
        var midnight = Ms(now.Date);
        return _hist.Where(s => s.end > midnight).Sum(s => (int)((s.end - Math.Max(s.start, midnight)) / 1000));
    }

    object[] WeekTop(DateTime now, string? current, int currentSec)
    {
        var since = Ms(now.Date.AddDays(-6));
        var d = _hist.Where(s => s.end > since).GroupBy(s => s.n).ToDictionary(g => g.Key, g => g.Sum(s => s.sec));
        if (current != null) d[current] = d.GetValueOrDefault(current) + currentSec;
        return d.OrderByDescending(kv => kv.Value).Take(5).Select(kv => (object)new { n = kv.Key, sec = kv.Value }).ToArray();
    }

    object[] Recent() => _hist.AsEnumerable().Reverse().Take(6).Select(s => (object)new { s.n, s.start, s.sec, avg = Math.Round(s.avg), low1 = Math.Round(s.low1), s.img }).ToArray();

    // ---- session
    void StartSession(int pid, string path, string exe, DateTime now)
    {
        var g = new GameInfo { Pid = pid, Path = path, Exe = exe, Start = now };
        try { g.Proc = Process.GetProcessById(pid); } catch { }
        Identify(g);
        _game = g;
        _fpsHist.Clear();
        _frames = 0; _frameSecs = 0; _maxFps = 0; _minFps = double.MaxValue; _lastRtssEnd = 0; _sessionLow1 = 0;
        _lastCpu = TimeSpan.Zero; _cpuPct = 0; _ramGb = 0;
        _lastPlayingPush = DateTime.MinValue; _lastSave = now;
        Program.Log($"game: {g.Name} ({g.Store}{(g.AppId != null ? " " + g.AppId : "")}) pid {pid} {path}");
    }

    Session Snapshot(DateTime end)
    {
        var g = _game!;
        return new Session(g.Name, g.Exe, g.AppId, g.Store, Ms(g.Start), Ms(end), (int)(end - g.Start).TotalSeconds,
            Math.Round(_frameSecs > 0 ? _frames / _frameSecs : 0, 1), Math.Round(_sessionLow1, 1), g.Img);
    }

    void SaveCurrent(DateTime now)
    {
        try { File.WriteAllText(Program.DataPath("current-session.json"), JsonSerializer.Serialize(Snapshot(now))); } catch { }
    }

    void EndSession(DateTime now)
    {
        if (_game == null) return;
        var s = Snapshot(now);
        Program.Log($"end: {s.n}, {s.sec / 60} min, avg {s.avg:0} fps, 1% low {s.low1:0}");
        if (s.sec >= 60) { _hist.Add(s); SaveHistory(); }
        try { File.Delete(Program.DataPath("current-session.json")); } catch { }
        _game = null; _idleCount = 0;
        try { _http.DeleteAsync("api/push/playing").Wait(1500); } catch { }
    }

    void UpdateProcess()
    {
        var p = _game?.Proc; if (p == null) return;
        try
        {
            p.Refresh();
            var cpu = p.TotalProcessorTime; var at = DateTime.UtcNow;
            if (_lastCpu != TimeSpan.Zero)
                _cpuPct = (cpu - _lastCpu).TotalMilliseconds / Math.Max(1, (at - _lastCpuAt).TotalMilliseconds) / Environment.ProcessorCount * 100;
            _lastCpu = cpu; _lastCpuAt = at;
            _ramGb = p.WorkingSet64 / 1073741824.0;
        }
        catch { }
    }

    void Push(string key, object body, int ttl = 0)
    {
        try
        {
            var c = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8);
            c.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            var r = _http.PostAsync("api/push/" + key + (ttl > 0 ? "?ttl=" + ttl : ""), c).Result;
            if (!r.IsSuccessStatusCode) Program.Log($"push {key}: {(int)r.StatusCode} {r.Content.ReadAsStringAsync().Result}");
        }
        catch (Exception ex) { if (Program.ConsoleOn) Program.Log("push: " + ex.Message); }
    }

    // Steam's game-folder check also matches Wallpaper Engine and its renderer helpers.
    static bool IsWallpaperEnginePath(string path) =>
        path.Contains(@"\steamapps\common\wallpaper_engine\", StringComparison.OrdinalIgnoreCase);

    // ---- process / window
    (string path, bool lib, string exe) Inspect(int pid)
    {
        if (_procCache.TryGetValue(pid, out var c)) return c;
        string path = ImagePath(pid);
        string low = path.ToLowerInvariant();
        bool lib = path != "" && (GameFolders.Any(low.Contains) || _folders.Any(f => low.StartsWith(f, StringComparison.Ordinal)));
        var res = (path, lib, Path.GetFileNameWithoutExtension(path));
        if (_procCache.Count > 500) _procCache.Clear();
        _procCache[pid] = res;
        return res;
    }

    static string ImagePath(int pid)
    {
        IntPtr h = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (h == IntPtr.Zero) return "";
        try
        {
            var sb = new StringBuilder(1024); int n = sb.Capacity;
            return QueryFullProcessImageNameW(h, 0, sb, ref n) ? sb.ToString() : "";
        }
        finally { CloseHandle(h); }
    }

    static int ForegroundPid(out IntPtr hwnd)
    {
        hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return 0;
        GetWindowThreadProcessId(hwnd, out int pid);
        return pid;
    }

    static bool IsFullscreen(IntPtr hwnd)
    {
        if (!GetWindowRect(hwnd, out RECT r)) return false;
        var mon = MonitorFromWindow(hwnd, 2);
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfoW(mon, ref mi)) return false;
        return r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top && r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
    }

    // ---- identifying the game
    static readonly Dictionary<string, (string appid, string name)?> _steamCache = new(StringComparer.OrdinalIgnoreCase);

    void Identify(GameInfo g)
    {
        string low = g.Path.ToLowerInvariant();
        int i = low.IndexOf(@"\steamapps\common\", StringComparison.Ordinal);
        if (i >= 0)
        {
            string lib = g.Path[..i];
            string dir = g.Path[(i + @"\steamapps\common\".Length)..].Split('\\')[0];
            var s = SteamApp(lib, dir);
            if (s != null)
            {
                g.Store = "Steam"; g.AppId = s.Value.appid; g.Name = s.Value.name;
                g.Img = SteamArt(g.AppId) ?? OldSteamCover + g.AppId + "/header.jpg"; // Tick replaces it once the store answers
                g.SteamMin = SteamPlaytime(g.AppId);
            }
            else g.Name = dir;
        }
        if (g.Name == "" && low.Contains(@"\epic games\")) { g.Store = "Epic"; g.Name = EpicName(g.Path) ?? ""; }
        if (g.Name == "" && low.Contains(@"\xboxgames\"))
        {
            g.Store = "Xbox";
            var m = Regex.Match(g.Path, @"\\XboxGames\\([^\\]+)", RegexOptions.IgnoreCase);
            if (m.Success) g.Name = m.Groups[1].Value;
        }
        if (g.Name == "")
        {
            try
            {
                var vi = FileVersionInfo.GetVersionInfo(g.Path);
                g.Name = new[] { vi.ProductName, vi.FileDescription }.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))?.Trim() ?? "";
            }
            catch { }
            if (g.Name == "") g.Name = g.Exe;
        }
        if (g.Store == "PC" && low.Contains(@"\gog")) g.Store = "GOG";
        g.Icon = IconPng(g.Path);
        // Xbox / Game Pass games (MSIX packages): official name and art from the public Microsoft Store catalog
        if (g.Store != "Steam" && PackageFamily(g.Pid) is { } pfn)
        {
            g.Store = "Xbox";
            _ = Task.Run(() => StoreArt(g, pfn));
        }
    }

    // ---- Steam covers: newer games keep the image under a hashed path, so the old fixed URL returns 404; the right URL
    // comes from the public store API, in the background (sends only the app ID, README > Privacy)
    const string OldSteamCover = "https://cdn.cloudflare.steamstatic.com/steam/apps/";
    static readonly Dictionary<string, (string? img, DateTime retry)> _steamArt = [];

    /// <summary>The official cover URL, or null while the lookup has not finished (network error: retried after 10 min).</summary>
    static string? SteamArt(string appid)
    {
        lock (_steamArt)
        {
            if (_steamArt.TryGetValue(appid, out var c) && (c.img != null || DateTime.Now < c.retry)) return c.img;
            _steamArt[appid] = (null, DateTime.Now.AddMinutes(10));
        }
        _ = Task.Run(() =>
        {
            try
            {
                using var doc = JsonDocument.Parse(_web.GetStringAsync($"https://store.steampowered.com/api/appdetails?appids={appid}&filters=basic").Result);
                var r = doc.RootElement.GetProperty(appid);
                string? img = r.GetProperty("success").GetBoolean() ? r.GetProperty("data").GetProperty("header_image").GetString() : null;
                Program.Log($"Steam: cover {appid} -> {img ?? "none in the store"}");
                lock (_steamArt) _steamArt[appid] = (img, DateTime.MaxValue);
            }
            catch (Exception ex) { Program.Log($"Steam: cover {appid}: {ex.Message}"); }
        });
        return null;
    }

    /// <summary>Replaces the old fixed URL in the sessions the tab shows (the last 6).</summary>
    void FixCovers()
    {
        bool changed = false;
        for (int i = Math.Max(0, _hist.Count - 6); i < _hist.Count; i++)
        {
            var s = _hist[i];
            if (s.appid == null || s.img?.StartsWith(OldSteamCover, StringComparison.Ordinal) != true) continue;
            if (SteamArt(s.appid) is not { } img) continue;
            _hist[i] = s with { img = img }; changed = true;
        }
        if (changed) SaveHistory();
    }

    static readonly Dictionary<string, (string? name, string? img, string? kind)> _storeCache = [];
    static readonly HashSet<string> _storeBusy = [];
    static readonly HttpClient _web = new() { Timeout = TimeSpan.FromSeconds(8) };

    /// <summary>true/false from the Store catalog; null while the (background) lookup has not finished.</summary>
    static bool? IsStoreGame(string pfn)
    {
        lock (_storeCache)
        {
            if (_storeCache.TryGetValue(pfn, out var c)) return c.kind == "Game";
            if (!_storeBusy.Add(pfn)) return null;
        }
        _ = Task.Run(() => { try { Lookup(pfn); } finally { lock (_storeCache) _storeBusy.Remove(pfn); } });
        return null;
    }

    static void StoreArt(GameInfo g, string pfn)
    {
        var res = Lookup(pfn);
        if (res.img != null) g.Img = res.img;
        if (!string.IsNullOrWhiteSpace(res.name)) g.Name = res.name!;
    }

    /// <summary>The Windows display locale ("pt-BR", "en-US"...), for the Store's market and language.</summary>
    static (string market, string lang) Locale()
    {
        var loc = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Control Panel\International", "LocaleName", null) as string ?? "en-US";
        var parts = loc.Split('-');
        return (parts.Length > 1 ? parts[^1] : "US", loc.ToLowerInvariant());
    }

    static (string? name, string? img, string? kind) Lookup(string pfn)
    {
        (string? name, string? img, string? kind) res;
        lock (_storeCache) if (_storeCache.TryGetValue(pfn, out res)) return res;
        res = (null, null, null);
        try
        {
            // sends the package family name plus the Windows display language/region (README > Privacy)
            var (market, lang) = Locale();
            var url = "https://displaycatalog.mp.microsoft.com/v7.0/products/lookup?alternateId=PackageFamilyName&value="
                + Uri.EscapeDataString(pfn) + $"&market={market}&languages={lang},en-us&fieldsTemplate=details";
            using var doc = JsonDocument.Parse(_web.GetStringAsync(url).Result);
            var prods = doc.RootElement.GetProperty("Products");
            if (prods.GetArrayLength() > 0)
            {
                res.kind = prods[0].TryGetProperty("ProductKind", out var pk) ? pk.GetString() : null;
                var lp = prods[0].GetProperty("LocalizedProperties")[0];
                res.name = lp.GetProperty("ProductTitle").GetString();
                var imgs = lp.GetProperty("Images").EnumerateArray().ToList();
                foreach (var purpose in new[] { "TitledHeroArt", "SuperHeroArt", "BoxArt", "Poster" })
                {
                    var im = imgs.FirstOrDefault(i => i.GetProperty("ImagePurpose").GetString() == purpose);
                    if (im.ValueKind != JsonValueKind.Object) continue;
                    var u = im.GetProperty("Uri").GetString() ?? "";
                    res.img = (u.StartsWith("//") ? "https:" + u : u) + "?w=480";
                    break;
                }
            }
            else res.kind = "Unknown"; // not in the catalog (system app, sideloaded): not treated as a game
            Program.Log($"Store: {pfn} -> {res.name} ({res.kind}) {(res.img != null ? "with art" : "no art")}");
        }
        catch (Exception ex) { Program.Log($"Store {pfn}: {ex.Message}"); return res; } // not cached: tried again later
        lock (_storeCache) _storeCache[pfn] = res;
        return res;
    }

    static string? PackageFamily(int pid)
    {
        IntPtr h = OpenProcess(0x1000, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            int len = 0;
            if (GetPackageFamilyName(h, ref len, null) != 122 || len <= 0) return null; // 122 = buffer too small, so it is a package
            var sb = new StringBuilder(len);
            return GetPackageFamilyName(h, ref len, sb) == 0 ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    static (string appid, string name)? SteamApp(string lib, string installdir)
    {
        string key = lib + "|" + installdir;
        if (_steamCache.TryGetValue(key, out var c)) return c;
        (string, string)? res = null;
        try
        {
            foreach (var f in Directory.GetFiles(Path.Combine(lib, "steamapps"), "appmanifest_*.acf"))
            {
                var txt = File.ReadAllText(f);
                var dir = Regex.Match(txt, "\"installdir\"\\s+\"([^\"]*)\"").Groups[1].Value;
                if (!dir.Equals(installdir, StringComparison.OrdinalIgnoreCase)) continue;
                res = (Regex.Match(txt, "\"appid\"\\s+\"(\\d+)\"").Groups[1].Value, Regex.Match(txt, "\"name\"\\s+\"([^\"]*)\"").Groups[1].Value);
                break;
            }
        }
        catch { }
        _steamCache[key] = res;
        return res;
    }

    /// <summary>Total minutes Steam has recorded for the game (localconfig.vdf of the signed-in Steam account).</summary>
    static long? SteamPlaytime(string? appid)
    {
        if (appid == null) return null;
        try
        {
            string steam = (Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string)?.Replace('/', '\\') ?? @"C:\Program Files (x86)\Steam";
            var user = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam\ActiveProcess", "ActiveUser", 0) is int u && u != 0 ? u.ToString() : null;
            var files = user != null ? [Path.Combine(steam, "userdata", user, "config", "localconfig.vdf")]
                : Directory.GetFiles(Path.Combine(steam, "userdata"), "localconfig.vdf", SearchOption.AllDirectories).OrderByDescending(f => new FileInfo(f).Length).ToArray();
            foreach (var f in files)
            {
                if (!File.Exists(f)) continue;
                var txt = File.ReadAllText(f);
                foreach (Match m in Regex.Matches(txt, "\"" + appid + "\"\\s*\\{((?:[^{}]|\\{[^{}]*\\})*)\\}"))
                {
                    var p = Regex.Match(m.Groups[1].Value, "\"Playtime\"\\s+\"(\\d+)\"");
                    if (p.Success) return long.Parse(p.Groups[1].Value);
                }
            }
        }
        catch { }
        return null;
    }

    static string? EpicName(string path)
    {
        try
        {
            foreach (var f in Directory.GetFiles(@"C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests", "*.item"))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(f));
                var loc = doc.RootElement.GetProperty("InstallLocation").GetString();
                if (!string.IsNullOrEmpty(loc) && path.StartsWith(loc.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                    return doc.RootElement.GetProperty("DisplayName").GetString();
            }
        }
        catch { }
        return null;
    }

    static string? IconPng(string path)
    {
        try
        {
            var icons = new IntPtr[1]; var ids = new int[1];
            Bitmap? bmp = null;
            if (PrivateExtractIconsW(path, 0, 128, 128, icons, ids, 1, 0) > 0 && icons[0] != IntPtr.Zero)
            {
                using var ico = Icon.FromHandle(icons[0]);
                bmp = ico.ToBitmap();
                DestroyIcon(icons[0]);
            }
            else
            {
                using var ico = Icon.ExtractAssociatedIcon(path);
                if (ico != null) bmp = ico.ToBitmap();
            }
            if (bmp == null) return null;
            using (bmp)
            using (var small = new Bitmap(64, 64))
            {
                using (var gr = Graphics.FromImage(small)) { gr.InterpolationMode = InterpolationMode.HighQualityBicubic; gr.DrawImage(bmp, 0, 0, 64, 64); }
                using var ms = new MemoryStream();
                small.Save(ms, ImageFormat.Png);
                return "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
            }
        }
        catch { return null; }
    }
    // ---- Win32
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(IntPtr mon, ref MONITORINFO mi);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageNameW(IntPtr h, int flags, StringBuilder sb, ref int size);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint PrivateExtractIconsW(string file, int index, int cx, int cy, IntPtr[] icons, int[] ids, uint n, uint flags);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern int GetPackageFamilyName(IntPtr h, ref int len, StringBuilder? name);
}
