using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Documents;
using SkiaSharp;

namespace CSCMasterPro.Infrastructure.Applications;

/// A part of a scanned page, as fractions of the page (left, top, width, height).
public record PageBox(double X, double Y, double W, double H);

/// One piece the operator kept: where it is on the page, its quarter turns (clockwise), the
/// degrees more to straighten it, and the upload slot it goes to.
public record PagePiece(double X, double Y, double W, double H, int Turns, string DocumentKey, DocumentSide Side, double Angle = 0);

/// A scanned A4 page with several proofs on it (Aadhaar front, ration card, photo ...): finds
/// each card on the white page, and cuts the pieces the operator checked into their upload
/// slots. Everything is done on this PC (no cloud).
public class ScanPageService(ApplicationService applications)
{
    public const int MaxPieces = 12;

    /// The cards and photos on a scanned page: boxes around what is not white paper, close
    /// marks joined into one, small specks and pen lines left out. Top to bottom, left to right.
    public static List<PageBox> FindPieces(byte[] page)
    {
        using var bitmap = ImageTools.Load(page);
        return bitmap is null ? [] : FindPieces(bitmap);
    }

    public static List<PageBox> FindPieces(SKBitmap page)
    {
        // A small copy is enough to find the cards (dust and scanner noise fade in it).
        var scale = Math.Min(1.0, 320.0 / page.Width);
        using var small = ImageTools.Resize(page, scale);
        int w = small.Width, h = small.Height;

        // "Ink": anything darker or more coloured than the paper.
        var ink = new bool[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var c = small.GetPixel(x, y);
                var max = Math.Max(c.Red, Math.Max(c.Green, c.Blue));
                var min = Math.Min(c.Red, Math.Min(c.Green, c.Blue));
                var lum = (c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000;
                ink[y * w + x] = lum < 205 || max - min > 45;
            }

        // Thicken the ink so the text, photo and border of one card join up.
        var r = Math.Max(2, w / 90);
        var sum = new int[(w + 1) * (h + 1)];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                sum[(y + 1) * (w + 1) + x + 1] = (ink[y * w + x] ? 1 : 0) + sum[y * (w + 1) + x + 1] + sum[(y + 1) * (w + 1) + x] - sum[y * (w + 1) + x];
        int Count(int x0, int y0, int x1, int y1) =>
            sum[y1 * (w + 1) + x1] - sum[y0 * (w + 1) + x1] - sum[y1 * (w + 1) + x0] + sum[y0 * (w + 1) + x0];
        var on = new bool[w * h];
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
                on[y * w + x] = Count(Math.Max(0, x - r), Math.Max(0, y - r), Math.Min(w, x + r + 1), Math.Min(h, y + r + 1)) > 0;

        // Connected parts and their boxes (pixels of the small copy).
        var boxes = new List<(int X0, int Y0, int X1, int Y1, int Pixels)>();
        var seen = new bool[w * h];
        var stack = new Stack<int>();
        for (var start = 0; start < on.Length; start++)
        {
            if (!on[start] || seen[start]) continue;
            int x0 = w, y0 = h, x1 = 0, y1 = 0, pixels = 0;
            stack.Push(start);
            seen[start] = true;
            while (stack.Count > 0)
            {
                var p = stack.Pop();
                int px = p % w, py = p / w;
                pixels++;
                x0 = Math.Min(x0, px); y0 = Math.Min(y0, py); x1 = Math.Max(x1, px); y1 = Math.Max(y1, py);
                foreach (var n in new[] { p - 1, p + 1, p - w, p + w })
                {
                    if (n < 0 || n >= on.Length || seen[n] || !on[n]) continue;
                    if ((n == p - 1 || n == p + 1) && n / w != py) continue;
                    seen[n] = true;
                    stack.Push(n);
                }
            }
            boxes.Add((x0, y0, x1, y1, pixels));
        }

        // Join parts that are close (a card's photo and its text), until nothing changes.
        var gap = Math.Max(3, w / 40);
        var merged = true;
        while (merged)
        {
            merged = false;
            for (var i = 0; i < boxes.Count && !merged; i++)
                for (var j = i + 1; j < boxes.Count && !merged; j++)
                {
                    var a = boxes[i];
                    var b = boxes[j];
                    if (a.X0 - gap > b.X1 || b.X0 - gap > a.X1 || a.Y0 - gap > b.Y1 || b.Y0 - gap > a.Y1) continue;
                    boxes[i] = (Math.Min(a.X0, b.X0), Math.Min(a.Y0, b.Y0), Math.Max(a.X1, b.X1), Math.Max(a.Y1, b.Y1), a.Pixels + b.Pixels);
                    boxes.RemoveAt(j);
                    merged = true;
                }
        }

        // Keep card-sized parts: not specks, not thin pen lines.
        var minSide = w * 0.08;
        return boxes
            .Where(b => b.X1 - b.X0 >= minSide && b.Y1 - b.Y0 >= minSide && (b.X1 - b.X0) * (b.Y1 - b.Y0) >= w * h * 0.012)
            .OrderBy(b => b.Y0 / (h / 12)).ThenBy(b => b.X0)
            .Take(MaxPieces)
            .Select(b =>
            {
                // A little paper around each piece (the box is of the thickened ink: take that back).
                var pad = r * 0.5;
                double x0 = Math.Max(0, b.X0 - pad), y0 = Math.Max(0, b.Y0 - pad);
                double x1 = Math.Min(w, b.X1 + 1 + pad), y1 = Math.Min(h, b.Y1 + 1 + pad);
                return new PageBox(x0 / w, y0 / h, (x1 - x0) / w, (y1 - y0) / h);
            })
            .ToList();
    }

    /// One piece cut from the page at full size, turned as the operator showed it; JPEG.
    public static byte[] Cut(SKBitmap page, PagePiece piece)
    {
        // A copy: CropFraction and RotateAny dispose what they are given, and the page is used again.
        var copy = page.Copy();
        using var part = ImageTools.CropFraction(copy, piece.X, piece.Y, piece.W, piece.H);
        var turns = ((piece.Turns % 4) + 4) % 4;
        using var turned = ImageTools.RotateAny(part, 90 * turns + Math.Clamp(piece.Angle, -45, 45));
        using var image = SKImage.FromBitmap(turned);
        return image.Encode(SKEncodedImageFormat.Jpeg, 92).ToArray();
    }

    public OperationResult<List<PageBox>> Find(byte[] page) =>
        ImageTools.Load(page) is { } bitmap
            ? OperationResult<List<PageBox>>.Success(Using(bitmap, FindPieces))
            : OperationResult<List<PageBox>>.Invalid("This file is not a picture. Scan the page as JPG or PNG.");

    /// Cuts the pieces the operator kept and uploads each into its slot, as if uploaded one by
    /// one (stored, read when its document is read, copied to the application folder).
    public async Task<OperationResult<ApplicationDto>> SplitAsync(
        Guid applicationId, byte[] page, IReadOnlyList<PagePiece> pieces, Guid userId, CancellationToken ct)
    {
        if (pieces.Count == 0) return OperationResult<ApplicationDto>.Invalid("Pick what at least one piece is.");
        if (pieces.Count > MaxPieces) return OperationResult<ApplicationDto>.Invalid("Too many pieces on one page.");
        if (pieces.GroupBy(p => (p.DocumentKey, p.Side)).Any(g => g.Count() > 1))
            return OperationResult<ApplicationDto>.Invalid("Two pieces are set to the same document. Give each piece its own.");
        using var bitmap = ImageTools.Load(page);
        if (bitmap is null) return OperationResult<ApplicationDto>.Invalid("This file is not a picture. Scan the page as JPG or PNG.");

        OperationResult<ApplicationDto>? last = null;
        var problems = new List<string>();
        foreach (var piece in pieces)
        {
            var jpg = Cut(bitmap, piece);
            var name = piece.Side == DocumentSide.Single ? $"{piece.DocumentKey}.jpg" : $"{piece.DocumentKey}-{piece.Side.ToString().ToLowerInvariant()}.jpg";
            var up = await applications.UploadAsync(applicationId, piece.DocumentKey, piece.Side, jpg, name, "image/jpeg", userId, ct);
            if (up.Status == ResultStatus.Success) last = up;
            else problems.Add($"{piece.DocumentKey} {piece.Side}: {up.Error}");
        }
        if (problems.Count > 0)
            return OperationResult<ApplicationDto>.Invalid(string.Join(" ", problems));
        return last ?? await applications.GetAsync(applicationId, ct);
    }

    /// Pieces cut out and turned, as pictures to print (nothing is stored). The same cutting as a split.
    public OperationResult<List<byte[]>> CutForPrint(byte[] page, IReadOnlyList<PagePiece> pieces)
    {
        if (pieces.Count == 0) return OperationResult<List<byte[]>>.Invalid("Pick at least one piece.");
        if (pieces.Count > MaxPieces) return OperationResult<List<byte[]>>.Invalid("Too many pieces on one page.");
        using var bitmap = ImageTools.Load(page);
        if (bitmap is null) return OperationResult<List<byte[]>>.Invalid("This file is not a picture. Scan the page as JPG or PNG.");
        return OperationResult<List<byte[]>>.Success([.. pieces.Select(p => Cut(bitmap, p))]);
    }

    private static T Using<T>(SKBitmap bitmap, Func<SKBitmap, T> use)
    {
        using (bitmap) return use(bitmap);
    }
}
