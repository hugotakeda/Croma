using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;

namespace Croma
{
    internal sealed class GamePicker : AppDialog
    {
        private readonly ListBox list;
        private readonly TextBlock hint;
        private readonly Button running, installed, refresh;
        private GameCatalog catalog;
        private bool showInstalled, loading, choseTab;
        public GameCandidate Selected { get; private set; }

        public GamePicker(Grid styles, GameCatalog sample = null) : base(styles, "Adicionar jogo", 536)
        {
            var body = new StackPanel { Margin = new Thickness(24, 20, 24, 16) };
            AddHeading(body, Title);
            body.Children.Add(Caption("Escolha um jogo para vincular o perfil de cor", new Thickness(0, 4, 0, 16)));
            var filters = new Grid();
            var tabs = new StackPanel { Orientation = Orientation.Horizontal };
            running = ActionButton("Em execução", "Button");
            running.Margin = new Thickness(0, 0, 8, 0);
            installed = ActionButton("Instalados", "Button");
            tabs.Children.Add(running); tabs.Children.Add(installed); filters.Children.Add(tabs);
            refresh = ActionButton("Atualizar", "Quiet");
            refresh.HorizontalAlignment = HorizontalAlignment.Right;
            filters.Children.Add(refresh); body.Children.Add(filters);

            hint = Caption("", new Thickness(0, 12, 0, 8));
            body.Children.Add(hint);
            list = new ListBox { Background = MainWindow.ColorBrush("#131520"), BorderBrush = MainWindow.ColorBrush("#353749"),
                BorderThickness = new Thickness(1), Padding = new Thickness(4), Height = 184 };
            list.Resources.Add(typeof(System.Windows.Controls.Primitives.ScrollBar), styles.Resources["CompactScrollBar"]);
            AutomationProperties.SetName(list, "Jogos encontrados");
            ScrollViewer.SetHorizontalScrollBarVisibility(list, ScrollBarVisibility.Disabled);
            list.ItemContainerStyle = (Style)XamlReader.Parse(@"<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ListBoxItem'>
                <Setter Property='HorizontalContentAlignment' Value='Stretch'/><Setter Property='Template'><Setter.Value>
                <ControlTemplate TargetType='ListBoxItem'><Border x:Name='Row' Background='Transparent' BorderThickness='1' BorderBrush='Transparent' CornerRadius='6' Padding='10,6' Margin='0,0,0,2'>
                <ContentPresenter/></Border><ControlTemplate.Triggers>
                <Trigger Property='IsMouseOver' Value='True'><Setter TargetName='Row' Property='Background' Value='#242637'/></Trigger>
                <Trigger Property='IsSelected' Value='True'><Setter TargetName='Row' Property='Background' Value='#2D2844'/><Setter TargetName='Row' Property='BorderBrush' Value='#6D5D9E'/></Trigger>
                </ControlTemplate.Triggers></ControlTemplate></Setter.Value></Setter></Style>");
            list.ItemTemplate = (DataTemplate)XamlReader.Parse(@"<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
                <StackPanel><TextBlock Text='{Binding Name}' Foreground='#F3F2FC' FontSize='13' FontWeight='SemiBold' TextTrimming='CharacterEllipsis'/>
                <TextBlock Text='{Binding Details}' Foreground='#A4A8C0' FontSize='11' Margin='0,2,0,0' TextTrimming='CharacterEllipsis'/></StackPanel></DataTemplate>");
            body.Children.Add(list);

            var manual = ActionButton("Adicionar manualmente", "Button");
            manual.Click += delegate { Selected = new GameCandidate(); DialogResult = true; };
            SetBody(body, "Continuar", Accept, manual);
            list.SelectionChanged += delegate { PrimaryAction.IsEnabled = list.SelectedItem != null; };
            list.MouseDoubleClick += delegate(object sender, MouseButtonEventArgs args)
            {
                if (ItemsControl.ContainerFromElement(list, args.OriginalSource as DependencyObject) is ListBoxItem) Accept();
            };
            running.Click += delegate { choseTab = true; showInstalled = false; RenderCatalog(); };
            installed.Click += delegate { choseTab = true; showInstalled = true; RenderCatalog(); };
            refresh.Click += async delegate { await Refresh(); };
            catalog = sample;
            showInstalled = sample != null && sample.Open.Count == 0 && sample.Installed.Count > 0;
            RenderCatalog();
            if (sample == null) Loaded += async delegate { await Refresh(); };
        }

        private async Task Refresh()
        {
            if (loading) return;
            loading = true; refresh.IsEnabled = false;
            RenderCatalog();
            try { catalog = await Task.Run(() => GameCatalog.Discover()); }
            catch (Exception)
            {
                loading = false; refresh.IsEnabled = true;
                hint.Text = "A busca falhou. Atualize a lista ou adicione o executável manualmente";
                return;
            }
            loading = false; refresh.IsEnabled = true;
            if (!choseTab) showInstalled = catalog.Installed.Count > 0 && !catalog.Open.Any(g => g.Source != "Janela aberta");
            RenderCatalog();
        }

        private void RenderCatalog()
        {
            SetSegment(running, !showInstalled);
            SetSegment(installed, showInstalled);
            var items = catalog == null ? new GameCandidate[0] : (showInstalled ? catalog.Installed : catalog.Open).ToArray();
            var previous = list.SelectedItem as GameCandidate;
            list.ItemsSource = items;
            if (previous != null)
                list.SelectedItem = items.FirstOrDefault(g => String.Equals(g.Executable, previous.Executable, StringComparison.OrdinalIgnoreCase) &&
                    String.Equals(g.Folder, previous.Folder, StringComparison.OrdinalIgnoreCase));
            if (list.SelectedItem == null && items.Length == 1) list.SelectedIndex = 0;
            PrimaryAction.IsEnabled = list.SelectedItem != null;
            hint.Text = loading ? "Buscando jogos neste computador…" : items.Length > 0
                ? (showInstalled ? "Jogos nas bibliotecas Steam e Epic Games" : "Escolha a janela do jogo na lista")
                : (showInstalled ? "Nenhum jogo encontrado na Steam ou na Epic Games" : "Abra o jogo e clique em Atualizar para encontrar a janela");
        }

        private void Accept()
        {
            Selected = list.SelectedItem as GameCandidate;
            if (Selected != null) DialogResult = true;
        }
    }
}
