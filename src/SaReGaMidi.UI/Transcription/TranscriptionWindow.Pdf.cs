using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using SaReGaMidi.Music.Score;

namespace SaReGaMidi.UI;

public partial class TranscriptionWindow
{
    private void ExportPdf_Click(object sender, RoutedEventArgs e)
    {
        if (!_canEdit || _busy || !CommitGrid())
            return;

        try
        {
            if (_studioWorkspace && MessageBox.Show(this, "Generate a PDF in this workspace?", "Export notation PDF",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                return;

            ScoreTabs.SelectedIndex = 0;
            UpdateBeats();
            NotationSheet.UpdateLayout();
            CompositionScore score = BuildScore();
            (ArtifactSettings settings, Action<string> write) = PrepareNotationPdf(score);
            WriteExport(score, ArtifactKind.Pdf, settings, write);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidDataException or FormatException or ArgumentException or InvalidOperationException)
        {
            StatusText.Text = $"Could not export PDF. {exception.Message}";
        }
    }

    internal (ArtifactSettings Settings, Action<string> Write) PrepareNotationPdf(CompositionScore score)
    {
        if (string.IsNullOrWhiteSpace(score.Title) || score.Sections.Count == 0)
            throw new InvalidDataException("Enter a title and at least one maatra before exporting the score.");

        TextBlock heading = new()
        {
            Text = score.Title, FontSize = 24, FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)FindResource("InkBrush"), Padding = new Thickness(0, 0, 0, 12)
        };
        heading.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        heading.Arrange(new Rect(heading.DesiredSize));

        FrameworkElement[] rows = [heading, .. NotationSheet.Children.OfType<FrameworkElement>()];
        ArtifactSettings settings = new(ShowChords.IsChecked == true ? _lastPassage : null, _sa, _tempo,
            (int)RareCutoff.Value, _smoothChords, ShowChords.IsChecked == true, (Application.Current as App)?.Settings.Theme.ToString());
        return (settings, path => WriteNotationPdf(rows, score.Title, (Brush)FindResource("CardBrush"), path));
    }

    internal static void WriteNotationPdf(FrameworkElement[] rows, string title, Brush background, string path)
    {
        const double pageWidth = 842;
        const double pageHeight = 595;
        const double margin = 32;
        const double usableWidth = pageWidth - 2 * margin;
        const double usableHeight = pageHeight - 2 * margin;
        double scale = Math.Min(0.85, usableWidth / rows.Max(row => row.ActualWidth));
        using PdfDocument document = new();
        document.Info.Title = title;
        XGraphics? graphics = null;
        double y = pageHeight;

        try
        {
            for (int index = 0; index < rows.Length; index++)
            {
                FrameworkElement row = rows[index];
                double width = row.ActualWidth;
                double height = row.ActualHeight;
                if (width <= 0 || height <= 0)
                    continue;

                double rowScale = Math.Min(scale, usableHeight / (height + 6));
                double required = height * rowScale + 6;
                if (row is TextBlock && index + 1 < rows.Length)
                    required += Math.Min(usableHeight - required, rows[index + 1].ActualHeight * scale + 6);
                if (y + required > pageHeight - margin)
                {
                    graphics?.Dispose();
                    PdfPage page = document.AddPage();
                    page.Width = XUnit.FromPoint(pageWidth);
                    page.Height = XUnit.FromPoint(pageHeight);
                    graphics = XGraphics.FromPdfPage(page);
                    y = margin;
                }

                DrawingVisual drawing = new();
                double rasterScale = Math.Min(2, 4096 / Math.Max(width, height));
                using (DrawingContext context = drawing.RenderOpen())
                {
                    Rect bounds = new(0, 0, width, height);
                    context.DrawRectangle(background, null, bounds);
                    context.DrawRectangle(new VisualBrush(row)
                    {
                        Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = bounds
                    }, null, bounds);
                }

                RenderTargetBitmap bitmap = new((int)Math.Ceiling(width * rasterScale),
                    (int)Math.Ceiling(height * rasterScale), 96 * rasterScale, 96 * rasterScale, PixelFormats.Pbgra32);
                bitmap.Render(drawing);
                PngBitmapEncoder encoder = new();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using MemoryStream stream = new();
                encoder.Save(stream);
                stream.Position = 0;
                using XImage image = XImage.FromStream(stream);
                graphics!.DrawImage(image, margin, y, width * rowScale, height * rowScale);
                y += height * rowScale + 6;
            }
        }
        finally
        {
            graphics?.Dispose();
        }

        document.Save(path);
    }
}
