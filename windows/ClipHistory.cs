using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

internal sealed class ClipHistory
{
    private const int ImageHistoryLimit = 50;

    internal sealed class Entry
    {
        internal string Path, Label, Text, Key;
        internal byte Kind;
        internal string ContentKey;
        internal DateTime? CopyTime;
        internal string CompressionLabel, Source;
    }

    private readonly string directory;
    private readonly Dictionary<string, Entry> entries = new Dictionary<string, Entry>();
    private readonly HashSet<string> deleted = new HashSet<string>();
    private readonly Dictionary<string, Entry> texts = new Dictionary<string, Entry>(StringComparer.Ordinal);
    private readonly Dictionary<string, Entry> images = new Dictionary<string, Entry>(StringComparer.Ordinal);
    private readonly SortedSet<Entry> ordered = new SortedSet<Entry>(Comparer<Entry>.Create(NewestFirst));
    private Entry[] snapshot;
    internal volatile bool SaveImages;
    internal readonly Task Ready;

    private static int NewestFirst(Entry a, Entry b)
    {
        int valid = b.CopyTime.HasValue.CompareTo(a.CopyTime.HasValue);
        return valid != 0 ? valid : String.CompareOrdinal(b.Key, a.Key);
    }

    private Dictionary<string, Entry> Index(Entry entry) { return entry.Kind == Wire.Image ? images : texts; }

    private void Add(Entry entry)
    {
        entries.Add(entry.Key, entry);
        ordered.Add(entry);
        Index(entry)[entry.ContentKey] = entry;
        snapshot = null;
    }

    private Entry[] Snapshot()
    {
        Ready.GetAwaiter().GetResult();
        lock (entries) return snapshot ?? (snapshot = ordered.ToArray());
    }

    internal ClipHistory(string directory, bool background = false)
    {
        this.directory = directory;
        Directory.CreateDirectory(directory);
        if (background) Ready = Task.Run((Action)Load);
        else { Load(); Ready = Task.FromResult(true); }
    }

    private void Load()
    {
        foreach (string path in Directory.GetFiles(directory, "*.deleted"))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (name.Length == 32 && name.All(Uri.IsHexDigit)) deleted.Add(name.ToLowerInvariant());
        }
        var files = new DirectoryInfo(directory).GetFiles("*.clip");
        var loaded = new Entry[files.Length];
        // Cold file opens dominate startup on Windows. Bound parallel reads for small
        // clips, and hold only one large photo at a time. Publish in enumeration order.
        const long small = 256 * 1024;
        var options = new ParallelOptions { MaxDegreeOfParallelism = files.Length < 64 ? 1 : 4 };
        Parallel.For(0, files.Length, options, i =>
        {
            if (files[i].Length <= small) loaded[i] = LoadEntry(files[i].FullName);
        });
        for (int i = 0; i < files.Length; i++)
        {
            Entry entry = files[i].Length > small ? LoadEntry(files[i].FullName) : loaded[i];
            if (entry == null) continue;
            if (deleted.Contains(entry.Key) || entries.ContainsKey(entry.Key))
            {
                try { File.Delete(entry.Path); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                continue;
            }
            entries.Add(entry.Key, entry);
            ordered.Add(entry);
        }
        // Populate from newest to oldest. A deletion must never remove the newer index entry.
        foreach (var entry in ordered.ToArray())
        {
            var index = Index(entry);
            if (index.ContainsKey(entry.ContentKey)) Delete(entry.Key);
            else index.Add(entry.ContentKey, entry);
        }
        TrimImages();
    }

    private static Entry LoadEntry(string path)
    {
        try
        {
            Frame frame = Read(path);
            if (frame == null || (frame.Kind != Wire.Text && frame.Kind != Wire.Image)) return null;
            return Describe(path, Key(frame.Id), frame);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
    }

    internal static string Key(byte[] id) { return BitConverter.ToString(id).Replace("-", "").ToLowerInvariant(); }

    private static long? CopyTimestamp(string key)
    {
        long stamp = Convert.ToInt64(key.Substring(0, 12), 16);
        return stamp >= 1577836800000L && stamp <= 4102444800000L ? (long?)stamp : null;
    }

    internal static Frame Read(string path)
    {
        using (var stream = File.OpenRead(path)) return Wire.ReadHistory(stream);
    }

    internal Frame[] Apply(Frame frame, bool local)
    {
        Ready.GetAwaiter().GetResult();
        lock (entries)
        {
            string key = Key(frame.Id);
            if (frame.Kind == Wire.Delete)
                return Delete(key) ? new[] { frame } : new Frame[0];
            if (deleted.Contains(key) || entries.ContainsKey(key) ||
                (frame.Kind == Wire.Image && local && !SaveImages)) return new Frame[0];

            string path = Path.Combine(directory, key + ".clip");
            var entry = Describe(path, key, frame);
            var changes = new List<Frame>();
            Entry duplicate;
            if (Index(entry).TryGetValue(entry.ContentKey, out duplicate) && NewestFirst(duplicate, entry) < 0)
            {
                if (Delete(key)) changes.Add(Tombstone(key));
                return changes.ToArray();
            }

            string pending = path + ".tmp";
            try
            {
                using (var stream = File.Create(pending)) Wire.WriteHistory(stream, frame);
                File.Move(pending, path);
            }
            finally { File.Delete(pending); }
            Add(entry);
            changes.Add(new Frame(frame.Kind == Wire.Text ? Wire.HistoryText : Wire.HistoryImage, frame.Id, frame.Data)
                .WithSource(frame.Source));
            if (duplicate != null && Delete(duplicate.Key)) changes.Add(Tombstone(duplicate.Key));
            if (entry.Kind == Wire.Image) changes.AddRange(TrimImages());
            return changes.ToArray();
        }
    }

    internal Frame[] Edit(string key, Frame replacement)
    {
        Ready.GetAwaiter().GetResult();
        lock (entries)
        {
            Entry previous;
            if (!entries.TryGetValue(key, out previous) || previous.Kind != Wire.Text ||
                previous.Text == Encoding.UTF8.GetString(replacement.Data)) return new Frame[0];
            Frame removal = Tombstone(key);
            byte[] id = (byte[])replacement.Id.Clone();
            Array.Copy(removal.Id, id, 6);
            string editedKey = Key(id);
            if (entries.ContainsKey(editedKey) || deleted.Contains(editedKey)) throw new IOException("无法生成编辑记录");
            var edited = new Frame(Wire.Text, id, replacement.Data).WithSource(previous.Source);
            var changes = new List<Frame>(Apply(edited, true));
            if (Delete(key)) changes.Insert(0, removal);
            return changes.ToArray();
        }
    }

    internal Entry[] Search(string query, DateTime? from = null, DateTime? through = null, byte? kind = null)
    {
        string term = query.Trim();
        var all = Snapshot();
        if (term.Length == 0 && !from.HasValue && !through.HasValue && !kind.HasValue)
            return (Entry[])all.Clone();
        return Array.FindAll(all, e => (!kind.HasValue || e.Kind == kind.Value) &&
            (!from.HasValue || e.CopyTime >= from.Value.Date) &&
            (!through.HasValue || e.CopyTime.HasValue && e.CopyTime.Value.Date <= through.Value.Date) &&
            (term.Length == 0 || e.Text.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0));
    }

    internal byte[] ImageInventory()
    {
        Ready.GetAwaiter().GetResult();
        lock (entries)
            return images.Values.Take(ImageHistoryLimit).SelectMany(e => Tombstone(e.Key).Id).ToArray();
    }

    internal IEnumerable<Frame> Replay()
    {
        Ready.GetAwaiter().GetResult();
        string[] tombstones;
        Entry[] current;
        lock (entries) { tombstones = deleted.ToArray(); current = Snapshot(); }
        foreach (string key in tombstones) yield return Tombstone(key);
        foreach (Entry entry in current)
        {
            Frame frame;
            try { frame = Read(entry.Path); }
            catch (IOException) { continue; }
            catch (UnauthorizedAccessException) { continue; }
            if (frame == null || frame.Kind != entry.Kind || Key(frame.Id) != entry.Key) continue;
            lock (entries) if (!entries.ContainsKey(entry.Key)) continue;
            yield return new Frame(frame.Kind == Wire.Text ? Wire.HistoryText : Wire.HistoryImage, frame.Id, frame.Data).WithSource(frame.Source);
        }
    }

    internal static Frame Tombstone(string key)
    {
        var id = new byte[Wire.IdSize];
        for (int i = 0; i < id.Length; i++) id[i] = Convert.ToByte(key.Substring(i * 2, 2), 16);
        return new Frame(Wire.Delete, id, new byte[0]);
    }

    private bool Delete(string key)
    {
        if (deleted.Contains(key)) return false;
        using (File.Create(Path.Combine(directory, key + ".deleted"))) { }
        deleted.Add(key);
        Entry entry;
        if (entries.TryGetValue(key, out entry))
        {
            entries.Remove(key);
            ordered.Remove(entry);
            var index = Index(entry);
            Entry indexed;
            if (index.TryGetValue(entry.ContentKey, out indexed) && indexed == entry) index.Remove(entry.ContentKey);
            snapshot = null;
            try { File.Delete(entry.Path); } catch (IOException) { }
        }
        return true;
    }

    private static Entry Describe(string path, string key, Frame frame)
    {
        string text = frame.Kind == Wire.Text ? Encoding.UTF8.GetString(frame.Data) : "图片";
        string label = text.Length <= 160 ? text :
            text.Substring(0, Char.IsHighSurrogate(text[159]) ? 159 : 160) + "…";
        label = label.Replace('\r', ' ').Replace('\n', ' ');
        long? stamp = CopyTimestamp(key);
        string contentKey = text;
        if (frame.Kind == Wire.Image)
            using (var sha = System.Security.Cryptography.SHA256.Create())
                contentKey = Convert.ToBase64String(sha.ComputeHash(frame.Data));
        return new Entry
        {
            Path = path, Key = key, Text = text, Label = label, Kind = frame.Kind,
            ContentKey = contentKey, Source = frame.Source,
            CompressionLabel = frame.Kind == Wire.Image ? Wire.CompressionLabel(frame.Id, frame.Data.Length) : null,
            CopyTime = stamp.HasValue ? DateTimeOffset.FromUnixTimeMilliseconds(stamp.Value).LocalDateTime : (DateTime?)null
        };
    }

    private IEnumerable<Frame> TrimImages()
    {
        var changes = new List<Frame>();
        if (images.Count <= ImageHistoryLimit) return changes;
        var overflow = images.Values.OrderBy(e => e, ordered.Comparer).Skip(ImageHistoryLimit).ToArray();
        foreach (Entry entry in overflow)
            if (Delete(entry.Key)) changes.Add(Tombstone(entry.Key));
        return changes;
    }
}
