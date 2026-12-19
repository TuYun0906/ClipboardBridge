package clip;

import java.io.*;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.*;

final class ClipHistory {
    private static final int IMAGE_HISTORY_LIMIT = 50;
    static final String SAVE_IMAGES = "historyImages";
    private final File folder;
    private final java.util.function.BooleanSupplier saveImages;
    private final Map<String, Entry> records = new HashMap<>();
    private final Set<String> deleted = new HashSet<>();
    private final Map<String, Entry> texts = new HashMap<>(), images = new HashMap<>();
    private static final Comparator<Entry> NEWEST = (a, b) -> {
        int valid = Boolean.compare(b.copiedAt != 0, a.copiedAt != 0);
        return valid == 0 ? b.key.compareTo(a.key) : valid;
    };
    private final SortedSet<Entry> ordered = new TreeSet<>(NEWEST);
    private List<Entry> snapshot;

    private Map<String, Entry> index(Entry entry) { return entry.kind == Wire.IMAGE ? images : texts; }

    ClipHistory(File folder, java.util.function.BooleanSupplier saveImages) {
        this.saveImages = saveImages;
        this.folder = folder;
        File[] files = folder.listFiles();
        if (files == null) return;
        for (File file : files) {
            String name = file.getName();
            if (name.matches("[a-f0-9]{32}\\.deleted")) deleted.add(name.substring(0, 32));
        }
        for (File file : files) {
            if (!file.getName().endsWith(".clip")) continue;
            try {
                Wire.Frame frame = read(file);
                if (frame.kind != Wire.TEXT && frame.kind != Wire.IMAGE) continue;
                String key = key(frame.id);
                if (deleted.contains(key) || records.containsKey(key)) file.delete();
                else records.put(key, new Entry(file, key, frame));
            } catch (IOException ignored) { }
        }
        ordered.addAll(records.values());
        for (Entry entry : new ArrayList<>(ordered)) {
            if (index(entry).putIfAbsent(entry.contentKey, entry) != null) {
                try { delete(entry.key); } catch (IOException ignored) { }
            }
        }
        try { trimImages(new ArrayList<>()); } catch (IOException ignored) { }
    }

    synchronized List<Wire.Frame> apply(Wire.Frame frame, boolean local) throws IOException {
        String key = key(frame.id);
        List<Wire.Frame> changes = new ArrayList<>();
        if (frame.kind == Wire.DELETE) {
            if (delete(key)) changes.add(frame);
            return changes;
        }
        if (deleted.contains(key) || records.containsKey(key) ||
                (frame.kind == Wire.IMAGE && local && !saveImages.getAsBoolean())) return changes;
        File file = new File(folder, key + ".clip");
        Entry incoming = new Entry(file, key, frame);
        Entry duplicate = index(incoming).get(incoming.contentKey);
        if (duplicate != null && NEWEST.compare(duplicate, incoming) < 0) {
            if (delete(key)) changes.add(tombstone(key));
            return changes;
        }
        ensureFolder();
        File pending = new File(file.getPath() + ".tmp");
        try {
            try (OutputStream out = Files.newOutputStream(pending.toPath())) { Wire.writeHistory(out, frame); }
            Files.move(pending.toPath(), file.toPath());
        } finally { pending.delete(); }
        records.put(key, incoming);
        index(incoming).put(incoming.contentKey, incoming);
        ordered.add(incoming);
        snapshot = null;
        changes.add(asHistory(frame));
        if (duplicate != null && delete(duplicate.key)) changes.add(tombstone(duplicate.key));
        if (incoming.kind == Wire.IMAGE) trimImages(changes);
        return changes;
    }

    synchronized List<Wire.Frame> edit(String key, Wire.Frame replacement) throws IOException {
        Entry previous = records.get(key);
        if (previous == null || previous.kind != Wire.TEXT ||
                previous.text.equals(new String(replacement.data, StandardCharsets.UTF_8)))
            return Collections.emptyList();
        Wire.Frame removal = tombstone(key);
        byte[] id = replacement.id.clone();
        System.arraycopy(removal.id, 0, id, 0, 6);
        String replacementKey = key(id);
        if (deleted.contains(replacementKey) || records.containsKey(replacementKey))
            throw new IOException("Duplicate history ID");
        List<Wire.Frame> changes = apply(new Wire.Frame(Wire.TEXT, id, replacement.data).withSource(previous.source), true);
        if (delete(key)) changes.add(0, removal);
        return changes;
    }

    synchronized List<Entry> entries() {
        if (snapshot == null) snapshot = Collections.unmodifiableList(new ArrayList<>(ordered));
        return snapshot;
    }

    // The snapshot is immutable. Filtering must not hold the lock used by network receivers.
    static List<Entry> filter(List<Entry> all, String query, int kind, long start, long end) {
        String term = query.trim().toLowerCase(Locale.ROOT);
        if (term.isEmpty() && kind == 0 && start == 0 && end == 0) return all;
        List<Entry> matches = new ArrayList<>();
        for (Entry entry : all) {
            if (kind != 0 && kind != entry.kind) continue;
            if ((start != 0 || end != 0) && (entry.copiedAt == 0 ||
                    start != 0 && entry.copiedAt < start || end != 0 && entry.copiedAt >= end)) continue;
            if (!term.isEmpty() && !entry.text.toLowerCase(Locale.ROOT).contains(term)) continue;
            matches.add(entry);
        }
        return matches;
    }

    synchronized byte[] imageInventory() {
        ByteArrayOutputStream ids = new ByteArrayOutputStream();
        for (Entry entry : images.values()) {
            byte[] id = tombstone(entry.key).id;
            ids.write(id, 0, id.length);
            if (ids.size() == IMAGE_HISTORY_LIMIT * Wire.ID_SIZE) break;
        }
        return ids.toByteArray();
    }

    void replay(SyncClient.Sender sender) throws IOException {
        List<String> tombstones;
        List<Entry> snapshot;
        synchronized (this) {
            tombstones = new ArrayList<>(deleted);
            snapshot = entries();
        }
        for (String key : tombstones) sender.send(tombstone(key));
        for (Entry entry : snapshot) {
            Wire.Frame frame;
            try { frame = read(entry.file); }
            catch (IOException unreadable) { continue; }
            if (frame.kind != entry.kind || !key(frame.id).equals(entry.key)) continue;
            synchronized (this) { if (!records.containsKey(entry.key)) continue; }
            sender.send(asHistory(frame));
        }
    }

    private void ensureFolder() throws IOException {
        if (!folder.isDirectory() && !folder.mkdirs()) throw new IOException("History folder unavailable");
    }

    private boolean delete(String key) throws IOException {
        if (deleted.contains(key)) return false;
        ensureFolder();
        File marker = new File(folder, key + ".deleted");
        if (!marker.createNewFile() && !marker.isFile()) throw new IOException("Cannot delete history item");
        deleted.add(key);
        Entry previous = records.remove(key);
        if (previous != null) {
            index(previous).remove(previous.contentKey, previous);
            ordered.remove(previous);
            snapshot = null;
            previous.file.delete();
        }
        return true;
    }

    private void trimImages(List<Wire.Frame> changes) throws IOException {
        if (images.size() <= IMAGE_HISTORY_LIMIT) return;
        List<Entry> sorted = new ArrayList<>(images.values());
        sorted.sort(NEWEST);
        for (int i = IMAGE_HISTORY_LIMIT; i < sorted.size(); i++) {
            String key = sorted.get(i).key;
            if (delete(key)) changes.add(tombstone(key));
        }
    }

    static Wire.Frame read(File file) throws IOException {
        try (InputStream in = Files.newInputStream(file.toPath())) {
            Wire.Frame frame = Wire.readHistory(in);
            if (frame == null) throw new IOException("Empty history entry");
            return frame;
        }
    }

    private static String key(byte[] id) {
        char[] chars = new char[id.length * 2];
        String digits = "0123456789abcdef";
        for (int i = 0; i < id.length; i++) {
            chars[2 * i] = digits.charAt((id[i] & 255) >>> 4);
            chars[2 * i + 1] = digits.charAt(id[i] & 15);
        }
        return new String(chars);
    }

    private static long copyTime(String key) {
        long time = Long.parseLong(key.substring(0, 12), 16);
        return time >= 1577836800000L && time <= 4102444800000L ? time : 0;
    }

    static Wire.Frame tombstone(String key) {
        byte[] id = new byte[Wire.ID_SIZE];
        for (int i = 0; i < id.length; i++) id[i] = (byte) Integer.parseInt(key.substring(i * 2, i * 2 + 2), 16);
        return new Wire.Frame(Wire.DELETE, id, new byte[0]);
    }

    private static Wire.Frame asHistory(Wire.Frame frame) {
        return new Wire.Frame(frame.kind == Wire.TEXT ? Wire.HISTORY_TEXT : Wire.HISTORY_IMAGE, frame.id, frame.data).withSource(frame.source);
    }

    static final class Entry {
        final File file;
        final String key, text, contentKey;
        final int kind;
        final long copiedAt;
        final String compressionLabel, source;
        Entry(File file, String key, Wire.Frame frame) {
            this.file = file;
            this.key = key;
            kind = frame.kind;
            source = frame.source;
            copiedAt = copyTime(key);
            compressionLabel = kind == Wire.IMAGE ? Wire.compressionLabel(frame.id, frame.data.length) : null;
            text = kind == Wire.TEXT ? new String(frame.data, StandardCharsets.UTF_8) : "图片";
            contentKey = kind == Wire.IMAGE ? imageDigest(frame.data) : text;
        }
    }

    private static String imageDigest(byte[] data) {
        try {
            byte[] digest = java.security.MessageDigest.getInstance("SHA-256").digest(data);
            return Base64.getEncoder().encodeToString(digest);
        } catch (java.security.NoSuchAlgorithmException unavailable) {
            throw new IllegalStateException(unavailable);
        }
    }
}
