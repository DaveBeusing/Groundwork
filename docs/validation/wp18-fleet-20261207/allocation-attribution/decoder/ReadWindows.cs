using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

internal sealed class ReadWindows
{
    private const int MaxFiles = 32, MaxRows = 200000, MaxLine = 65536;
    private const long MaxCompressedFile = 64L * 1024 * 1024, MaxCompressedTotal = 256L * 1024 * 1024, MaxCharacters = 128L * 1024 * 1024;
    private readonly Dictionary<int, List<Range>> ranges;
    internal object Declaration { get; }
    private ReadWindows(Dictionary<int, List<Range>> ranges, object declaration) { this.ranges = ranges; Declaration = declaration; }

    internal static ReadWindows Load(string argument, long? traceFrequency = null, long? traceStart = null, long? traceEnd = null)
    {
        string directory = Path.GetFullPath(argument);
        if (!Directory.Exists(directory)) throw new InvalidDataException("Window directory does not exist.");
        var files = Directory.EnumerateFiles(directory, "*-allocation-stages.csv.gz", SearchOption.TopDirectoryOnly).Take(MaxFiles + 1).OrderBy(p => p, StringComparer.Ordinal).ToArray();
        if (files.Length == 0 || files.Length > MaxFiles) throw new InvalidDataException("Require1..32 allocation stage CSV gzip files.");
        var ranges = new Dictionary<int, List<Range>>();
        var fileEvidence = new List<object>(files.Length);
        long compressed = 0, characters = 0;
        int rows = 0, headerOverlappingRows = 0;
        foreach (string file in files)
        {
            var info = new FileInfo(file);
            compressed = checked(compressed + info.Length);
            if (info.Length <= 0 || info.Length > MaxCompressedFile || compressed > MaxCompressedTotal) throw new InvalidDataException("Window compressed input bound exceeded.");
            string hash = Hash(file);
            int fileRows = 0;
            using (var stream = File.OpenRead(file))
            using (var gzip = new GZipStream(stream, CompressionMode.Decompress))
            using (var reader = new StreamReader(gzip))
            {
                string header = Line(reader, ref characters) ?? throw new InvalidDataException("Missing window CSV header.");
                string[] names = header.Split(',');
                var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < names.Length; i++)
                    if (!columns.TryAdd(names[i], i)) throw new InvalidDataException("Duplicate window CSV column.");
                int before = Column(columns, "qpcBefore"), after = Column(columns, "qpcAfter");
                int threadBefore = Column(columns, "osThreadBefore"), threadAfter = Column(columns, "osThreadAfter");
                string? line;
                while ((line = Line(reader, ref characters)) is not null)
                {
                    if (++rows > MaxRows) throw new InvalidDataException("More than200000 window rows.");
                    string[] values = line.Split(',');
                    if (values.Length != names.Length) throw new InvalidDataException("Window CSV column count mismatch.");
                    long low = Number(values[before]), high = Number(values[after]);
                    long tid = Number(values[threadBefore]);
                    if (low <= 0 || high < low || tid <= 0 || tid > int.MaxValue || Number(values[threadAfter]) != tid)
                        throw new InvalidDataException("Invalid QPC range or changing/unavailable OS thread in selected window row.");
                    if (!ranges.TryGetValue((int)tid, out var list)) ranges.Add((int)tid, list = new());
                    list.Add(new(low, high)); fileRows++;
                    if (traceStart is > 0 && traceEnd >= traceStart && low <= traceEnd && high >= traceStart) headerOverlappingRows++;
                }
            }
            if (Hash(file) != hash) throw new InvalidDataException("Window CSV changed during loading.");
            fileEvidence.Add(new { file, compressedBytes = info.Length, sha256 = hash, rows = fileRows });
        }
        if (rows == 0) throw new InvalidDataException("Window selection contains no rows.");
        foreach (var list in ranges.Values)
        {
            list.Sort((a, b) => a.Start.CompareTo(b.Start));
            int written = 0;
            foreach (var item in list.ToArray())
            {
                if (written > 0 && item.Start <= list[written - 1].End)
                    list[written - 1] = new(list[written - 1].Start, Math.Max(list[written - 1].End, item.End));
                else list[written++] = item;
            }
            if (written < list.Count) list.RemoveRange(written, list.Count - written);
        }
        long? reportFrequency = null;
        string? reportHash = null;
        string reportPath = Path.Combine(directory, "report.json");
        if (File.Exists(reportPath))
        {
            if (new FileInfo(reportPath).Length > 8L * 1024 * 1024) throw new InvalidDataException("Window report exceeds8MiB.");
            reportHash = Hash(reportPath);
            using var report = JsonDocument.Parse(File.ReadAllBytes(reportPath));
            if (report.RootElement.TryGetProperty("environment", out var environment) && environment.TryGetProperty("stopwatchFrequency", out var frequency) && frequency.TryGetInt64(out long value)) reportFrequency = value;
            if (Hash(reportPath) != reportHash) throw new InvalidDataException("Window report changed during loading.");
        }
        if (reportFrequency is > 0 && traceFrequency is > 0 && reportFrequency != traceFrequency)
            throw new InvalidDataException("Window and trace QPC frequencies differ; raw-QPC filtering cannot be joined.");
        return new(ranges, new
        {
            enabled = true, directory, pattern = "*-allocation-stages.csv.gz", recursive = false,
            files = fileEvidence, rows, mergedRanges = ranges.Values.Sum(v => v.Count), osThreads = ranges.Keys.Order().ToArray(),
            predicate = "targetPID AND exact OS thread AND qpcBefore <= rawQpc <= qpcAfter; inclusive union of declared ranges",
            detailScope = "Only allocation detail records are filtered. Whole-trace event/type/stack counts remain present. Raw input trace is preserved unchanged.",
            qpcMeaning = "CSV QPCBefore/After surround the measured read observation, including metadata margin; they do not isolate Fleet.Prepare alone.",
            traceFrequency, reportFrequency, reportSha256 = reportHash, headerOverlappingRows,
            clockJoin = reportFrequency is > 0 && traceFrequency is > 0 ? "FREQUENCIES_MATCH_USER_SELECTED_CLOCK_DOMAIN_STILL_REQUIRES_INDEPENDENT_JOIN" : "FREQUENCY_METADATA_INCOMPLETE_JOIN_UNVERIFIED",
            omissionIsNotZeroAllocation = true, noOverlappingWindowsMeansUnverifiedJoin = headerOverlappingRows == 0
        });
    }

    internal bool Contains(int thread, long qpc)
    {
        if (!ranges.TryGetValue(thread, out var list)) return false;
        int low = 0, high = list.Count;
        while (low < high) { int middle = low + (high - low) / 2; if (list[middle].Start <= qpc) low = middle + 1; else high = middle; }
        return low > 0 && qpc <= list[low - 1].End;
    }
    private static int Column(Dictionary<string, int> names, string name) => names.TryGetValue(name, out int index) ? index : throw new InvalidDataException("Missing window column: " + name);
    private static long Number(string text) => long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value) ? value : throw new InvalidDataException("Malformed window integer.");
    private static string? Line(StreamReader reader, ref long characters)
    {
        var line = new StringBuilder(256);
        while (true)
        {
            int next = reader.Read();
            if (next < 0) return line.Length == 0 ? null : line.ToString().TrimEnd('\r');
            if (++characters > MaxCharacters) throw new InvalidDataException("Window decompressed character bound exceeded.");
            if (next == '\n') return line.ToString().TrimEnd('\r');
            if (line.Length == MaxLine) throw new InvalidDataException("Window CSV line bound exceeded.");
            line.Append((char)next);
        }
    }
    private static string Hash(string path) { using var stream = File.OpenRead(path); return Convert.ToHexStringLower(SHA256.HashData(stream)); }
    private readonly record struct Range(long Start, long End);
}
