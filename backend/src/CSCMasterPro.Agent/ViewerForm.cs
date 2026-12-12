using CSCMasterPro.Domain.Dtos;

namespace CSCMasterPro.Agent;

/// Shows one application image on this PC: turn, zoom, and Read again (the new details go
/// to the server; the browser shows them after a refresh). The full picture stays on this PC.
public sealed class ViewerForm : Form
{
    private readonly AgentViewRequest _request;
    private readonly LocalStore _store;
    private readonly AgentConnection _connection;
    private readonly PictureBox _picture = new() { SizeMode = PictureBoxSizeMode.Zoom };
    private readonly Panel _canvas = new() { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.FromArgb(241, 245, 249) };
    private readonly Label _status = new() { AutoSize = true, Padding = new Padding(8, 8, 8, 0) };
    private readonly Button _readAgain = new() { Text = "Read again", AutoSize = true };
    private string _path;
    private Image? _original;
    private int _turns;
    private float _zoom;   // 0 = fit to window

    public ViewerForm(AgentViewRequest request, LocalStore store, AgentConnection connection)
    {
        _request = request;
        _store = store;
        _connection = connection;
        _path = request.Path;
        Text = $"{request.Title} - CSCMasterPro Agent";
        Size = new Size(1000, 750);
        StartPosition = FormStartPosition.CenterScreen;
        TopMost = true;
        KeyPreview = true;

        var bar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(6) };
        Button B(string text, string tip, Action click)
        {
            var b = new Button { Text = text, AutoSize = true };
            new ToolTip().SetToolTip(b, tip);
            b.Click += (_, _) => click();
            bar.Controls.Add(b);
            return b;
        }
        B("↺", "Turn left", () => Turn(-1));
        B("↻", "Turn right", () => Turn(1));
        B("−", "Zoom out", () => Zoom(0.8f));
        B("+", "Zoom in", () => Zoom(1.25f));
        B("Fit", "Fit to window", () => { _zoom = 0; Layout(); });
        _readAgain.Enabled = request.CanRead;
        _readAgain.Click += async (_, _) => await ReadAgainAsync();
        bar.Controls.Add(_readAgain);
        bar.Controls.Add(_status);

        _canvas.Controls.Add(_picture);
        _canvas.Resize += (_, _) => Layout();
        Controls.Add(_canvas);
        Controls.Add(bar);
        KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) Close(); };

        LoadImage();
        SetStatus(request.CanRead ? "Picture sideways? Turn it upright, then Read again." : "");
    }

    private void LoadImage()
    {
        _original?.Dispose();
        using var stream = new MemoryStream(File.ReadAllBytes(_path));   // no file lock
        // A full copy: Windows reads the pixels of a picture from a stream only when it draws it, so
        // drawing after the stream is closed fails ("A generic error occurred in GDI+").
        using var read = Image.FromStream(stream);
        _original = new Bitmap(read);
        _turns = 0;
        Show(_original);
    }

    private void Show(Image source)
    {
        var shown = (Image)source.Clone();
        var flip = (((_turns % 4) + 4) % 4) switch
        {
            1 => RotateFlipType.Rotate90FlipNone,
            2 => RotateFlipType.Rotate180FlipNone,
            3 => RotateFlipType.Rotate270FlipNone,
            _ => RotateFlipType.RotateNoneFlipNone,
        };
        shown.RotateFlip(flip);
        _picture.Image?.Dispose();
        _picture.Image = shown;
        Layout();
    }

    private void Turn(int quarter)
    {
        _turns += quarter;
        if (_original is not null) Show(_original);
        var t = ((_turns % 4) + 4) % 4;
        SetStatus(t == 0 ? "" : $"Turned {t * 90}°. Read again to read it this way.");
    }

    private void Zoom(float factor)
    {
        if (_picture.Image is null) return;
        var fit = FitScale();
        _zoom = Math.Clamp((_zoom == 0 ? fit : _zoom) * factor, 0.05f, 8f);
        Layout();
    }

    private float FitScale() => _picture.Image is null ? 1 : Math.Min(
        (float)Math.Max(50, _canvas.ClientSize.Width - 4) / _picture.Image.Width,
        (float)Math.Max(50, _canvas.ClientSize.Height - 4) / _picture.Image.Height);

    private new void Layout()
    {
        if (_picture.Image is null) return;
        var scale = _zoom == 0 ? FitScale() : _zoom;
        _picture.Size = new Size((int)(_picture.Image.Width * scale), (int)(_picture.Image.Height * scale));
        _picture.Location = new Point(Math.Max(0, (_canvas.ClientSize.Width - _picture.Width) / 2),
                                      Math.Max(0, (_canvas.ClientSize.Height - _picture.Height) / 2));
    }

    private async Task ReadAgainAsync()
    {
        _readAgain.Enabled = false;
        SetStatus("Reading… (about 15 seconds)");
        try
        {
            var turns = _turns;
            var reading = await Task.Run(() => _store.Reread(_path, turns, _request.ExpectedCard));
            if (reading.Error is { } error)
            {
                SetStatus(error);
                return;
            }
            var serverError = await _connection.SendRereadAsync(_request.ApplicationId, _request.JobDocumentId, reading);
            if (reading.Path is not null) _path = reading.Path;
            LoadImage();
            SetStatus(serverError ?? "Details updated. Refresh the application in the browser to see them.");
        }
        catch (Exception e)
        {
            SetStatus($"Could not read again: {e.GetBaseException().Message}");
        }
        finally
        {
            _readAgain.Enabled = _request.CanRead;
        }
    }

    private void SetStatus(string text) => _status.Text = text;

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _picture.Image?.Dispose();
        _original?.Dispose();
        base.OnFormClosed(e);
    }
}
