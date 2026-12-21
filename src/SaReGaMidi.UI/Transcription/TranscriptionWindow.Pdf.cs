using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace SaReGaMidi.UI;

public partial class TranscriptionWindow
{
    private void ExportPdf_Click(object sender, RoutedEventArgs e)
    {
        if (!_canEdit || _busy || !CommitGrid())
            return;

        try
        {
            string title = BuildScore().Title;
            if (string.IsNullOrWhiteSpace(title))
                throw new InvalidDataException("Enter a title before exporting the score.");

            string folder = Path.Combine(_workspace.FolderPath, "artifacts");
            Directory.CreateDirectory(folder);
            string destination;
            if (_studioWorkspace)
            {
                if (MessageBox.Show(this, "Generate a PDF in this workspace?", "Export notation PDF",
                    MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
                    return;
                destination = NewArtifactPath(folder, ".pdf");
            }
            else
            {
                SaveFileDialog dialog = new()
                {
                    Title = "Export notation PDF", InitialDirectory = folder,
                    Filter = "PDF document (*.pdf)|*.pdf", DefaultExt = ".pdf",
                    FileName = string.Join("_", title.Split(Path.GetInvalidFileNameChars()))
                };
                if (dialog.ShowDialog(this) != true)
                    return;
                destination = dialog.FileName;
            }

            ScoreTabs.SelectedIndex = 0;
            UpdateBeats();
            NotationSheet.UpdateLayout();

            TextBlock heading = new()
            {
                Text = title, FontSize = 24, FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("InkBrush"), Padding = new Thickness(0, 0, 0, 12)
            };
            heading.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            heading.Arrange(new Rect(heading.DesiredSize));

            FrameworkElement[] rows = [heading, .. NotationSheet.Children.OfType<FrameworkElement>()];
            string temporary = Path.Combine(Path.GetDirectoryName(destination)!, $"{Guid.NewGuid():N}.tmp");
            try
            {
                WriteNotationPdf(rows, title, (Brush)FindResource("CardBrush"), temporary);
                File.Move(temporary, destination, overwrite: !_studioWorkspace);
            }
            finally
            {
                File.Delete(temporary);
            }
            GeneratedStudioArtifact = _studioWorkspace;
            StatusText.Text = $"Exported PDF to {destination}";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or InvalidDataException or FormatException or ArgumentException or InvalidOperationException)
        {
            StatusText.Text = $"Could not export PDF. {exception.Message}";
        }
    }

    private static void WriteNotationPdf(FrameworkElement[] rows, string title, Brush background, string path)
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
