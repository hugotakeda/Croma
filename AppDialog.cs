using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;

namespace Croma
{
    internal abstract class AppDialog : Window
    {
        private readonly Grid styles, frame;
        private readonly Border surface;
        protected Button PrimaryAction;

        protected AppDialog(Grid styles, string title, double width)
        {
            this.styles = styles;
            Title = title;
            Icon = MainWindow.ResourceIcon();
            Width = width;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            WindowStyle = WindowStyle.None;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = MainWindow.ColorBrush("#171925");
            Foreground = MainWindow.ColorBrush("#F3F2FC");
            FontFamily = new FontFamily("Segoe UI");
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 40, GlassFrameThickness = new Thickness(0), ResizeBorderThickness = new Thickness(0), CornerRadius = new CornerRadius(8) });
            frame = new Grid { UseLayoutRounding = true };
            frame.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
            frame.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            frame.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            surface = new Border { Background = Background, BorderBrush = MainWindow.ColorBrush("#353749"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Child = frame };
            Content = surface;

            var chrome = new Grid { Margin = new Thickness(12, 0, 6, 0) };
            var brand = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            brand.Children.Add(new Image { Source = Icon, Width = 20, Height = 20, Margin = new Thickness(0, 0, 8, 0) });
            brand.Children.Add(new TextBlock { Text = "Croma", FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, Foreground = Foreground });
            chrome.Children.Add(brand);
            var close = ActionButton("\uE8BB", "Quiet");
            close.FontFamily = new FontFamily("Segoe MDL2 Assets");
            close.Width = 32; close.MinHeight = 32; close.Padding = new Thickness(0);
            close.HorizontalAlignment = HorizontalAlignment.Right; close.VerticalAlignment = VerticalAlignment.Center;
            close.Click += delegate { Close(); };
            AutomationProperties.SetName(close, "Fechar janela");
            WindowChrome.SetIsHitTestVisibleInChrome(close, true);
            chrome.Children.Add(close);
            frame.Children.Add(new Border { BorderBrush = MainWindow.ColorBrush("#303246"), BorderThickness = new Thickness(0, 0, 0, 1), Child = chrome });
        }

        protected void SetBody(FrameworkElement body, string action, Action accept, Button extra = null)
        {
            Grid.SetRow(body, 1);
            frame.Children.Add(body);
            var actions = new Grid { Margin = new Thickness(24, 12, 24, 12) };
            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = ActionButton("Cancelar", "Quiet");
            cancel.IsCancel = true;
            cancel.Margin = new Thickness(0, 0, 8, 0);
            PrimaryAction = ActionButton(action, "Primary");
            PrimaryAction.IsDefault = true;
            PrimaryAction.Click += delegate { accept(); };
            right.Children.Add(cancel);
            right.Children.Add(PrimaryAction);
            actions.Children.Add(right);
            if (extra != null) { extra.HorizontalAlignment = HorizontalAlignment.Left; actions.Children.Add(extra); }
            var footer = new Border { BorderBrush = MainWindow.ColorBrush("#303246"), BorderThickness = new Thickness(0, 1, 0, 0), Child = actions };
            Grid.SetRow(footer, 2);
            frame.Children.Add(footer);
        }

        protected Button ActionButton(string text, string style)
        {
            return new Button { Style = (Style)styles.Resources[style], Content = text, MinHeight = 36, Padding = new Thickness(12, 6, 12, 6) };
        }

        protected void SetSegment(Button button, bool selected)
        {
            button.Background = MainWindow.ColorBrush(selected ? "#302A48" : "#202232");
            button.BorderBrush = MainWindow.ColorBrush(selected ? "#7565A6" : "#353749");
            button.Foreground = MainWindow.ColorBrush(selected ? "#E9E2FF" : "#BBC0D4");
            AutomationProperties.SetItemStatus(button, selected ? "Selecionado" : "");
        }

        protected void AddHeading(Panel body, string text)
        {
            body.Children.Add(new TextBlock { Text = text, Foreground = Foreground, FontSize = 24, FontWeight = FontWeights.SemiBold });
        }

        protected TextBlock Label(string text)
        {
            return new TextBlock { Text = text, Foreground = Foreground, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 8) };
        }

        protected TextBlock Caption(string text, Thickness margin)
        {
            return new TextBlock { Text = text, FontSize = 12, Foreground = MainWindow.ColorBrush("#A4A8C0"), TextWrapping = TextWrapping.Wrap, Margin = margin };
        }

        protected TextBox Input(string label, string value, int length)
        {
            var input = new TextBox { Style = (Style)styles.Resources["DialogInput"], Text = value ?? "", MaxLength = length };
            AutomationProperties.SetName(input, label);
            return input;
        }

        internal void Snapshot(string path)
        {
            surface.Measure(new Size(Width, Double.PositiveInfinity));
            int height = (int)Math.Ceiling(surface.DesiredSize.Height);
            surface.Arrange(new Rect(0, 0, Width, height));
            surface.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)Width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(surface);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(path)) encoder.Save(stream);
        }
    }
}
