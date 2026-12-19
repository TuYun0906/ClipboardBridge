package clip;

import java.io.File;
import java.nio.ByteBuffer;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.*;

final class AndroidHistoryCheck {
    static final long START = 1760000000000L;

    static Wire.Frame frame(int kind, long time, String body) {
        byte[] id = ByteBuffer.allocate(Wire.ID_SIZE).putLong(time << 16).array();
        return new Wire.Frame(kind, id, body.getBytes(StandardCharsets.UTF_8)).withSource("主机");
    }

    private static void check(boolean result, String message) {
        if (!result) throw new AssertionError(message);
    }

    public static void main(String[] args) throws Exception {
        byte[] header = new byte[21];
        header[0] = Wire.IMAGE; header[17] = 1; header[18] = (byte)128;
        java.io.InputStream shortFile = new java.io.ByteArrayInputStream(header) {
            @Override public int read(byte[] buffer, int offset, int count) {
                if (buffer.length >= 1024 * 1024) throw new AssertionError("Allocated a missing image");
                return super.read(buffer, offset, count);
            }
        };
        try { Wire.readHistory(shortFile); throw new AssertionError("Accepted truncated history"); }
        catch (java.io.EOFException expected) { }
        File dir = new File(args[0], "android-history");
        ClipHistory history = new ClipHistory(dir, () -> true);
        for (int i = 0; i < 130; i++) history.apply(frame(Wire.TEXT, START + i, "第" + i + "条 Record"), true);
        List<ClipHistory.Entry> original = history.entries();
        check(original.get(0).text.startsWith("第129条"), "Sort order");
        history.apply(frame(Wire.TEXT, START + 500, "第3条 Record").withSource("平板"), false);
        history.apply(frame(Wire.TEXT, START + 400, "第3条 Record"), false);
        check(original.size() == 130 && original.get(0).text.startsWith("第129条"), "Snapshot changed while searching");
        check(history.entries().size() == 130 && "平板".equals(history.entries().get(0).source), "Latest source");
        for (int i = 0; i < 53; i++) history.apply(frame(Wire.IMAGE, START + 600 + i, "image" + i), true);
        history.apply(frame(Wire.IMAGE, START + 700, "image52"), true);
        history = new ClipHistory(dir, () -> false);
        history.apply(frame(Wire.IMAGE, START + 800, "disabled"), true);
        check(history.entries().size() == 180 && history.imageInventory().length == 50 * Wire.ID_SIZE,
                "Retention or image switch");
        check(history.entries().get(0).copiedAt == START + 700, "Duplicate image order");
        ClipHistory.Entry removed = history.entries().get(0);
        history.apply(ClipHistory.tombstone(removed.key), true);
        history.apply(frame(Wire.IMAGE, START + 900, "image52"), false);
        check(history.entries().size() == 180 && history.entries().get(0).copiedAt == START + 900, "Re-copy after delete");
        List<ClipHistory.Entry> range = ClipHistory.filter(history.entries(), " record ", Wire.TEXT, START + 15, START + 20);
        check(range.size() == 5 && range.get(0).copiedAt == START + 19 && range.get(4).copiedAt == START + 15,
                "Inclusive start and exclusive next day");
        check(ClipHistory.filter(history.entries(), "图片", Wire.IMAGE, 0, 0).size() == 50, "Image-only list");
        check(ClipHistory.filter(history.entries(), "Record", Wire.IMAGE, 0, 0).isEmpty(), "Term and type intersection");
        Files.delete(history.entries().get(0).file.toPath());
        List<Wire.Frame> restored = new ArrayList<>();
        history.replay(restored::add);
        check(restored.stream().filter(f -> f.kind == Wire.HISTORY_TEXT).count() == 130, "Missing file interrupted replay");
        check(restored.stream().filter(f -> f.kind == Wire.HISTORY_IMAGE).count() == 49, "Missing file replayed");
        System.out.println("PASS: Android history ordering, snapshots, retention, latest source, deletion and damaged replay");
    }
}
