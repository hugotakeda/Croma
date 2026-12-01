using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ellipse = System.Windows.Shapes.Ellipse;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Croma
{
    internal sealed class MainWindow : Window
    {
        private const int DefaultWidth = 840, DefaultHeight = 620, MinimumWidth = 660, MinimumHeight = 460;
        private readonly Grid root;
        private readonly bool demo;
        private readonly Preferences preferences;
        private readonly List<Adjustment> sliders = new List<Adjustment>();
        private readonly DispatcherTimer poll, commit;
        private List<Monitor> monitors = new List<Monitor>();
        private ColorSession session;
        private Forms.NotifyIcon tray;
        private Forms.ContextMenuStrip trayMenu;
        private Profile active, selected, manual;
        private Profile foregroundProfile;
        private Monitor monitor;
        private string lastSignature, startupNote, restoringError, foregroundDevice, sessionMonitorKey, lastGame;
        private readonly Stopwatch colorClock = Stopwatch.StartNew();
        private long foregroundSeen, nextColorCheck, lastColorRewrite;
        private int colorRetries;
        private bool updating, dirty, topologyChanged, hidToTray;

        public MainWindow(bool demoMode)
        {
            demo = demoMode;
            Title = "Croma";
            Icon = ResourceIcon();
            Width = Math.Min(DefaultWidth, SystemParameters.WorkArea.Width);
            Height = Math.Min(DefaultHeight, SystemParameters.WorkArea.Height);
            MinWidth = Math.Min(MinimumWidth, Width);
            MinHeight = Math.Min(MinimumHeight, Height);
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.CanResize;
            Background = ColorBrush("#10111A");
            WindowChrome.SetWindowChrome(this, new WindowChrome { CaptionHeight = 56, GlassFrameThickness = new Thickness(0), ResizeBorderThickness = new Thickness(6), CornerRadius = new CornerRadius(0) });
            using (var markup = Assembly.GetExecutingAssembly().GetManifestResourceStream("Croma.Main.xaml"))
                root = (Grid)XamlReader.Load(markup);
            Content = root;

            bool migrated = false;
            try { preferences = demo ? Store.Defaults() : Store.Load(out migrated); }
            catch (Exception ex) { preferences = Store.Defaults(); startupNote = "Preferências: " + ex.Message; }
            if (!demo)
            {
                try { session = new ColorSession(); }
                catch (Exception ex) { restoringError = ex.Message; }
            }

            commit = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(420) };
            commit.Tick += delegate { commit.Stop(); SaveSettings(); Synchronize(false); };
            poll = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(650) };
            poll.Tick += delegate { Poll(); };
            BuildSliders();
            Bind();
            RefreshMonitors();
            if (session != null && session.HasPending) RestoreDisplays();
            Choose(preferences.Profiles.FirstOrDefault(p => p.Id == preferences.Selected) ?? preferences.Profiles.FirstOrDefault());
            if (migrated) MarkDirty();
            UpdateAutomaticSwitch();
            SetIdle();
            if (startupNote != null) Notify("Preferências", startupNote, true);

            if (!demo)
            {
                CreateTray();
                SystemEvents.DisplaySettingsChanged += DisplayChanged;
                Closing += OnClosing;
                StateChanged += OnStateChanged;
                poll.Start();
            }
        }

        private TElement T<TElement>(string name) where TElement : FrameworkElement { return (TElement)root.FindName(name); }

        private Style S(string name) { return (Style)root.Resources[name]; }

        internal static Brush ColorBrush(string color) { return (Brush)new BrushConverter().ConvertFromString(color); }

        internal static ImageSource ResourceIcon()
        {
            using (var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Croma.icon.ico"))
                return new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames.First();
        }

        private void Bind()
        {
            Click("AddGame", AddGame);
            Click("AddProfile", () => Edit(null));
            Click("EditProfile", () => { if (selected != null) Edit(selected); });
            Click("ProfileMenu", ShowProfileMenu);
            Click("ApplyProfile", () => { if (selected != null) ApplyManual(selected); });
            Click("RestoreMonitor", RestoreByUser);
            Click("ResetProfile", Reset);
            Click("ImportProfiles", Import);
            Click("ExportProfiles", Export);
            Click("ChooseMonitor", MonitorMenu);
            Click("Minimize", HideToTray);
            Click("Maximize", () => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized);
            Click("CloseApp", () => { if (preferences.Automatic && tray != null) HideToTray(); else Close(); });
            foreach (string name in new[] { "Automatic", "Minimize", "Maximize", "CloseApp" })
                WindowChrome.SetIsHitTestVisibleInChrome(T<FrameworkElement>(name), true);
            var toggle = T<CheckBox>("Automatic");
            toggle.Click += delegate { SetAutomatic(toggle.IsChecked == true); };
        }

        private void Click(string name, Action action) { T<Button>(name).Click += delegate { action(); }; }

        private void BuildSliders()
        {
            AddAdjustment("LightControls", "Brilho", "Ajuste digital", -20, 20, 0, p => p.Brightness, (p, n) => p.Brightness = n, Signed);
            AddAdjustment("LightControls", "Gama", "Tons médios", 80, 125, 100, p => p.Gamma, (p, n) => p.Gamma = n,
                n => (n / 100d).ToString("0.00", CultureInfo.GetCultureInfo("pt-BR")));
            AddAdjustment("ColorControls", "Vibrância", "Intensidade das cores", -50, 50, 0, p => p.Vibrance, (p, n) => p.Vibrance = n, Signed);
            AddAdjustment("ColorControls", "Temperatura", "Frio  ↔  Quente", -25, 25, 0, p => p.Warmth, (p, n) => p.Warmth = n, Signed);
        }

        private static string Signed(int value) { return value > 0 ? "+" + value : value.ToString(); }

        private void AddAdjustment(string region, string label, string hint, int min, int max, int neutral,
            Func<Profile, int> get, Action<Profile, int> set, Func<int, string> format)
        {
            var slider = new Slider { Style = S("ColorSlider"), Minimum = min, Maximum = max, Value = neutral, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(slider, label);
            var readout = new TextBlock { Text = format(neutral), FontSize = 12, FontFamily = new FontFamily("Consolas"),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var box = new Border { Background = ColorBrush("#202234"), BorderBrush = ColorBrush("#34374D"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6), Height = 29, Margin = new Thickness(12, 0, 0, 0), Child = readout };
            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold });
            labels.Children.Add(new TextBlock { Text = hint, FontSize = 10, Foreground = ColorBrush("#9B9FBA"), Margin = new Thickness(0, 2, 0, 0) });
            var row = new Grid { Height = 40 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(128) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
            row.Children.Add(labels);
            Grid.SetColumn(slider, 1); row.Children.Add(slider);
            Grid.SetColumn(box, 2); row.Children.Add(box);
            T<StackPanel>(region).Children.Add(row);
            sliders.Add(new Adjustment { Slider = slider, Get = get });
            slider.ValueChanged += delegate
            {
                int value = (int)Math.Round(slider.Value);
                readout.Text = format(value);
                if (updating || selected == null) return;
                set(selected, value);
                MarkDirty();
            };
        }

        private void Choose(Profile profile)
        {
            string previous = preferences.Selected;
            selected = profile;
            preferences.Selected = profile == null ? null : profile.Id;
            var has = selected != null;
            T<TextBlock>("ProfileTitle").Text = has ? profile.Name : "Nenhum perfil selecionado";
            T<TextBlock>("ProfileType").Text = has && profile.Kind == "game" ? "Perfil de jogo" : has ? "Perfil de situação" : "";
            T<TextBlock>("ProfileExe").Text = !has ? "Crie ou importe um perfil para começar." : profile.Kind == "game" ? profile.Executable : "Ativação manual";
            T<TextBlock>("ProfileExe").ToolTip = has && profile.Kind == "game" ? profile.Executable : null;
            T<StackPanel>("Adjustments").IsEnabled = T<Button>("ApplyProfile").IsEnabled = T<Button>("ProfileMenu").IsEnabled = T<Button>("EditProfile").IsEnabled = has;
            ReadSliders();
            RenderLibrary();
            if (previous != preferences.Selected) MarkDirty();
        }

        private void ReadSliders()
        {
            updating = true;
            var values = selected ?? new Profile();
            foreach (var item in sliders) item.Slider.Value = item.Get(values);
            updating = false;
        }

        private void RenderLibrary()
        {
            var games = T<StackPanel>("GameList");
            var modes = T<StackPanel>("ModeList");
            games.Children.Clear(); modes.Children.Clear();
            foreach (var profile in preferences.Profiles)
                (profile.Kind == "game" ? games : modes).Children.Add(ProfileItem(profile));
            foreach (var area in new[] { games, modes })
                if (area.Children.Count == 0) area.Children.Add(new TextBlock { Text = area == games ? "Nenhum jogo adicionado" : "Nenhum perfil de situação",
                    Foreground = ColorBrush("#A0A3BA"), FontSize = 11, Margin = new Thickness(8, 4, 0, 8) });
            T<Button>("ExportProfiles").IsEnabled = preferences.Profiles.Count > 0;
        }

        private Button ProfileItem(Profile profile)
        {
            var badge = new TextBlock { Text = Glyph(profile), FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 14,
                Foreground = ColorBrush(profile.Kind == "game" ? "#C6B9FF" : "#A4AFE0"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(37) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
            row.Children.Add(new Border { Background = ColorBrush(profile.Kind == "game" ? "#332950" : "#292D42"),
                CornerRadius = new CornerRadius(7), Width = 29, Height = 29, HorizontalAlignment = HorizontalAlignment.Left, Child = badge });
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = profile.Name, FontSize = 12, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            if (profile.Kind == "game") text.Children.Add(new TextBlock { Text = System.IO.Path.GetFileName(profile.Executable), FontSize = 10,
                Foreground = ColorBrush("#A2A5BE"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) });
            Grid.SetColumn(text, 1); row.Children.Add(text);
            if (active == profile)
            {
                var dot = new Ellipse { Width = 6, Height = 6, Fill = ColorBrush("#7EE2BC") };
                Grid.SetColumn(dot, 2); row.Children.Add(dot);
            }
            var button = new Button { Style = S("ProfileButton"), Content = row, ToolTip = profile.Name };
            AutomationProperties.SetName(button, profile.Name);
            if (selected == profile)
            {
                button.Background = ColorBrush("#2B2447");
                button.BorderBrush = ColorBrush("#6E5EAB");
            }
            button.Click += delegate { if (selected != profile) Choose(profile); };
            return button;
        }

        private string Glyph(Profile profile)
        {
            if (profile.Kind == "game") return "\uE7FC";
            if (profile.Name == "Cinema") return "\uE8B2";
            if (profile.Name == "Noturno") return "\uE708";
            return "\uE7F4";
        }

        private void Reset()
        {
            if (selected == null) return;
            selected.Brightness = selected.Warmth = selected.Vibrance = 0;
            selected.Gamma = 100;
            ReadSliders(); MarkDirty();
        }

        private void AddGame()
        {
            if (preferences.Profiles.Count >= 250) { Notify("Biblioteca cheia", "Remova um perfil para adicionar outro.", true); return; }
            var picker = new GamePicker(root) { Owner = this };
            if (picker.ShowDialog() != true) return;
            var game = picker.Selected;
            var previous = Store.Match(preferences.Profiles, game.Executable);
            if (previous != null)
            {
                Choose(previous);
                Notify("Jogo na biblioteca", "O perfil de " + previous.Name + " já está disponível.", false);
                return;
            }
            Edit(null, game);
        }

        private void Edit(Profile existing, GameCandidate game = null)
        {
            if (existing == null && preferences.Profiles.Count >= 250) { Notify("Biblioteca cheia", "Remova um perfil para criar outro.", true); return; }
            var editor = new ProfileDialog(root, existing, game) { Owner = this };
            if (editor.ShowDialog() != true) return;
            var result = editor.Result;
            if (existing == null) preferences.Profiles.Add(result);
            else { existing.Name = result.Name; existing.Kind = result.Kind; existing.Executable = result.Executable; }
            Choose(existing ?? result);
            MarkDirty();
        }

        private void ShowProfileMenu()
        {
            if (selected == null) return;
            var items = ProfileActions();
            OpenMenu(T<Button>("ProfileMenu"), items);
        }

        private List<MenuItem> ProfileActions()
        {
            var items = new List<MenuItem> { Item("Duplicar perfil", Duplicate, "\uE8C8") };
            var preferred = preferences.Profiles.First(p => p.Kind == selected.Kind && String.Equals(p.Executable, selected.Executable, StringComparison.OrdinalIgnoreCase));
            if (selected.Kind == "game" && preferred != selected)
                items.Add(Item("Preferir na ativação automática", () =>
                {
                    int index = preferences.Profiles.IndexOf(preferred);
                    preferences.Profiles.Remove(selected);
                    preferences.Profiles.Insert(index, selected);
                    RenderLibrary(); MarkDirty(); Synchronize(true);
                    Notify("Preferência salva", selected.Name + " tem prioridade para este executável.", false);
                }, "\uE735"));
            var delete = Item("Excluir perfil", Delete, "\uE74D");
            delete.Foreground = ColorBrush("#F2B6AC");
            items.Add(delete);
            return items;
        }

        private void Duplicate()
        {
            if (preferences.Profiles.Count >= 250) { Notify("Biblioteca cheia", "Remova um perfil para duplicar outro.", true); return; }
            var copy = selected.Copy();
            copy.Id = Guid.NewGuid().ToString("N");
            copy.Name = copy.Name.Substring(0, Math.Min(52, copy.Name.Length)) + " (cópia)";
            preferences.Profiles.Insert(preferences.Profiles.IndexOf(selected) + 1, copy);
            Choose(copy); MarkDirty();
            if (copy.Kind == "game") Notify("Perfil duplicado", "Use o menu do perfil para alterar a prioridade de ativação automática.", false);
        }

        private void Delete()
        {
            if (MessageBox.Show(this, "Excluir o perfil “" + selected.Name + "”?", "Excluir perfil", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            var deleting = selected;
            preferences.Profiles.Remove(deleting);
            if (manual == deleting) manual = null;
            UpdateAutomaticSwitch();
            Choose(preferences.Profiles.FirstOrDefault());
            MarkDirty(); Synchronize(true);
        }

        private void Import()
        {
            var dialog = new OpenFileDialog { Title = "Importar perfis Croma", Filter = "Perfis Croma (*.json)|*.json", CheckFileExists = true };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                var imported = Store.Import(dialog.FileName);
                if (preferences.Profiles.Count + imported.Count > 250) throw new InvalidDataException("A importação ultrapassa o limite de 250 perfis.");
                preferences.Profiles.AddRange(imported);
                Choose(imported[0]); MarkDirty();
                Notify("Perfis importados", imported.Count + (imported.Count == 1 ? " perfil adicionado à biblioteca." : " perfis adicionados à biblioteca."), false);
            }
            catch (Exception ex) { Notify("Falha ao importar", ex.Message, true); }
        }

        private void Export()
        {
            var dialog = new SaveFileDialog { Title = "Exportar perfis Croma", FileName = "perfis-croma.json", Filter = "Perfis Croma (*.json)|*.json", AddExtension = true, DefaultExt = ".json" };
            if (dialog.ShowDialog(this) != true) return;
            try { Store.Export(dialog.FileName, preferences.Profiles); Notify("Perfis exportados", System.IO.Path.GetFileName(dialog.FileName), false); }
            catch (Exception ex) { Notify("Falha ao exportar", ex.Message, true); }
        }

        private void MarkDirty()
        {
            if (demo) return;
            dirty = true;
            T<TextBlock>("SaveStatus").Text = "Salvando alterações…";
            commit.Stop(); commit.Start();
        }

        private Boolean SaveSettings()
        {
            if (!dirty) return true;
            try { Store.Save(preferences); dirty = false; T<TextBlock>("SaveStatus").Text = "Alterações salvas automaticamente"; return true; }
            catch (Exception ex) { T<TextBlock>("SaveStatus").Text = "Falha ao salvar"; Notify("Falha ao salvar perfis", ex.Message, true); return false; }
        }

        private void DisplayChanged(object sender, EventArgs args) { Dispatcher.BeginInvoke((Action)(() => topologyChanged = true)); }

        private void RefreshMonitors()
        {
            if (demo) monitors = new List<Monitor> { new Monitor { Key = "sample", Title = "Monitor principal", Details = "Tela de demonstração  ·  2560 × 1440", Tone = true, VibranceDriver = "AMD" } };
            else
            {
                try { monitors = Display.List(); }
                catch (Exception ex) { monitors = new List<Monitor>(); startupNote = "Monitores: " + ex.Message; }
            }
            SetOutput(Display.SelectMonitor(monitors, preferences.Monitor, preferences.FollowGameMonitor ? foregroundDevice : null));
        }

        private void SetOutput(Monitor output)
        {
            monitor = output;
            T<TextBlock>("MonitorTitle").Text = monitor == null ? "Monitor indisponível" : monitor.Title;
            var detail = T<TextBlock>("MonitorDetail");
            detail.Text = monitor == null ? "Conecte ou selecione um monitor." : monitor.Details;
            detail.ToolTip = detail.Text;
            T<TextBlock>("MonitorSupport").Text = monitor == null ? "" : monitor.Hdr ? "Cor avançada ou HDR ativo. Use SDR para aplicar." :
                (monitor.Tone ? "Luz e tom: compatível" : "Luz e tom: indisponível") + "  ·  " +
                (monitor.VibranceDriver == null ? "Vibrância: indisponível" : "Vibrância: " + monitor.VibranceDriver);
            T<Button>("ChooseMonitor").IsEnabled = monitors.Count > 0;
        }

        private void MonitorMenu()
        {
            var follow = Item("Seguir monitor do jogo", FollowGame, "\uE7F4");
            follow.IsCheckable = true;
            follow.IsChecked = preferences.FollowGameMonitor;
            var items = new List<MenuItem> { follow };
            foreach (var target in monitors)
            {
                var item = Item(target.Title + "  ·  " + target.Details, () => ChangeMonitor(target), "\uE7F4");
                item.IsCheckable = true;
                item.IsChecked = !preferences.FollowGameMonitor && target == monitor;
                items.Add(item);
            }
            OpenMenu(T<Button>("ChooseMonitor"), items);
        }

        private void ChangeMonitor(Monitor target)
        {
            if (!preferences.FollowGameMonitor && target == monitor) return;
            preferences.FollowGameMonitor = false;
            preferences.Monitor = target.Key;
            MarkDirty(); Synchronize(true);
        }

        private void FollowGame()
        {
            preferences.FollowGameMonitor = true;
            MarkDirty(); Synchronize(true);
        }

        private MenuItem Item(string text, Action action, string glyph)
        {
            var item = new MenuItem { Header = text, Style = S("PopupItem"), Icon = new TextBlock { Text = glyph, FontSize = 13,
                FontFamily = new FontFamily("Segoe MDL2 Assets") } };
            item.Click += delegate { action(); };
            return item;
        }

        private ContextMenu MakeMenu(IEnumerable<MenuItem> items)
        {
            var menu = new ContextMenu { Style = S("PopupMenu"), Placement = PlacementMode.Bottom, VerticalOffset = 4 };
            foreach (var item in items) menu.Items.Add(item);
            return menu;
        }

        private void OpenMenu(Button anchor, IEnumerable<MenuItem> items)
        {
            var menu = MakeMenu(items);
            menu.PlacementTarget = anchor;
            anchor.ContextMenu = menu;
            menu.IsOpen = true;
        }

        private void Poll()
        {
            if (topologyChanged)
            {
                topologyChanged = false;
                RefreshMonitors();
                nextColorCheck = Math.Min(nextColorCheck, colorClock.ElapsedMilliseconds + 500);
            }
            Synchronize(false);
        }

        private void SetAutomatic(bool enabled)
        {
            preferences.Automatic = enabled;
            manual = null;
            foregroundProfile = null;
            foregroundDevice = null;
            UpdateAutomaticSwitch(); MarkDirty(); Synchronize(true);
        }

        private void ApplyManual(Profile profile)
        {
            manual = profile;
            foregroundProfile = null;
            foregroundDevice = null;
            UpdateAutomaticSwitch(); Synchronize(true);
        }

        private void RestoreByUser()
        {
            SetAutomatic(false);
            if (restoringError == null) Notify("Monitor restaurado", "A ativação automática está pausada.", false);
        }

        private void UpdateAutomaticSwitch()
        {
            var toggle = T<CheckBox>("Automatic");
            bool paused = preferences.Automatic && manual != null;
            toggle.IsChecked = preferences.Automatic && !paused;
            toggle.Content = paused ? "Retomar automático" : "Ativação automática";
            var close = T<Button>("CloseApp");
            string action = preferences.Automatic ? "Ocultar na bandeja" : "Fechar Croma";
            close.ToolTip = action;
            AutomationProperties.SetName(close, action);
        }

        private void Synchronize(bool force)
        {
            if (demo) return;
            long now = colorClock.ElapsedMilliseconds;
            TrackForeground(now);
            var target = manual ?? foregroundProfile;
            string gameDevice = preferences.FollowGameMonitor ? foregroundDevice : null;
            var output = Display.SelectMonitor(monitors, preferences.Monitor, gameDevice);
            if (monitor != output) SetOutput(output);
            string outputKey = output == null ? null : output.Key;
            string signature = target == null ? "idle" : outputKey + "|" + (output == null ? "" : output.Device + "|" + output.Hdr) + "|" + target.Signature;
            bool verifying = !force && signature == lastSignature;
            if (!force && commit.IsEnabled && target != null && target == active) return;
            if (verifying && (now < nextColorCheck || target == null && restoringError == null)) return;
            if (!verifying) colorRetries = 3;
            nextColorCheck = now + (verifying ? 4000 : 1100);
            lastSignature = signature;
            var previous = active;
            active = null;
            if (target == null) { RestoreDisplays(); sessionMonitorKey = null; SetIdle(); }
            else if (session == null) Notify("Ajustes indisponíveis", restoringError, true);
            else
            {
                try
                {
                    if (sessionMonitorKey != null && sessionMonitorKey != outputKey) RestoreDisplays();
                    sessionMonitorKey = outputKey;
                    bool applied, needsWrite;
                    bool mayWrite = !verifying || colorRetries > 0;
                    string note = session.Apply(output, target, out applied, out needsWrite, mayWrite);
                    if (verifying && needsWrite && mayWrite)
                    {
                        colorRetries--;
                        lastColorRewrite = now;
                        nextColorCheck = now + 1800;
                    }
                    if (verifying && applied && !needsWrite && now - lastColorRewrite >= 15000) colorRetries = 3;
                    if (needsWrite && !mayWrite && foregroundProfile != null)
                        note += " Tente o modo janela sem bordas.";
                    if (applied) active = target;
                    string title = (applied ? "Ativo · " : "Ajuste indisponível · ") + target.Name;
                    string location = output == null ? "" : (String.IsNullOrWhiteSpace(output.Model) ? output.Title : output.Model);
                    string detail = String.IsNullOrEmpty(note) ? "Monitor: " + location + (manual == null ? " · Jogo em primeiro plano" : " · Ativação manual") : note;
                    if (foregroundProfile != null) lastGame = title + (location.Length == 0 ? "" : " · " + location) + (String.IsNullOrEmpty(note) ? "" : " · " + note);
                    Notify(title, detail, !applied || !String.IsNullOrEmpty(note));
                }
                catch (Exception ex) { Notify("Falha ao aplicar perfil", ex.Message, true); }
            }
            if (active != previous) RenderLibrary();
        }

        private void TrackForeground(long now)
        {
            if (manual == null ? !preferences.Automatic : manual.Kind != "game")
            {
                foregroundProfile = null;
                foregroundDevice = null;
                return;
            }
            var window = WindowsApps.Foreground();
            var candidates = manual == null ? preferences.Profiles : (IEnumerable<Profile>)new[] { manual };
            var game = window == null ? null : Store.MatchForeground(candidates, window.Executable);
            if (game != null)
            {
                foregroundProfile = game;
                foregroundDevice = window.MonitorDevice;
                foregroundSeen = now;
            }
            else if (now - foregroundSeen >= 1200 || !preferences.Profiles.Contains(foregroundProfile))
            {
                foregroundProfile = null;
                foregroundDevice = null;
            }
        }

        private void SetIdle()
        {
            if (restoringError != null) { Notify("Restauração pendente", restoringError, true); return; }
            if (startupNote != null) { Notify("Preferências ou monitor", startupNote, true); return; }
            if (preferences.Automatic)
            {
                Notify("Ativação automática ligada", lastGame == null ? "Aguardando um jogo em primeiro plano." : "Último jogo: " + lastGame, false);
            }
            else Notify("Pronto", "Aplique um perfil ou ligue a ativação automática.", false);
        }

        private bool RestoreDisplays()
        {
            if (session == null) return restoringError == null;
            try
            {
                bool restored = session.Restore(monitors);
                restoringError = session.Error;
                return restored;
            }
            catch (Exception ex) { restoringError = ex.Message; return false; }
        }

        private void Notify(string title, string detail, bool warning)
        {
            T<TextBlock>("StatusTitle").Text = title;
            var description = T<TextBlock>("StatusDetail");
            description.Text = detail ?? ""; description.ToolTip = description.Text;
            T<Ellipse>("StatusDot").Fill = ColorBrush(warning ? "#EFC18C" : "#7EE2BC");
        }

        private void CreateTray()
        {
            trayMenu = new Forms.ContextMenuStrip();
            trayMenu.Opening += delegate
            {
                while (trayMenu.Items.Count > 0) trayMenu.Items[0].Dispose();
                trayMenu.Items.Add("Abrir Croma", null, (sender, args) => ShowFromTray());
                bool auto = preferences.Automatic && manual == null;
                var toggle = new Forms.ToolStripMenuItem("Ativação automática") { Checked = auto };
                toggle.Click += delegate { SetAutomatic(!auto); };
                trayMenu.Items.Add(toggle);
                var profiles = new Forms.ToolStripMenuItem("Aplicar perfil") { Enabled = preferences.Profiles.Count > 0 };
                foreach (var profile in preferences.Profiles)
                {
                    var item = new Forms.ToolStripMenuItem(profile.Name) { Checked = profile == active };
                    item.Click += delegate { ApplyManual(profile); };
                    profiles.DropDownItems.Add(item);
                }
                trayMenu.Items.Add(profiles);
                trayMenu.Items.Add("Restaurar monitor", null, (sender, args) => RestoreByUser());
                trayMenu.Items.Add(new Forms.ToolStripSeparator());
                trayMenu.Items.Add("Sair", null, (sender, args) => Close());
            };
            using (var icon = Assembly.GetExecutingAssembly().GetManifestResourceStream("Croma.icon.ico"))
                tray = new Forms.NotifyIcon { Text = "Croma", Icon = new System.Drawing.Icon(icon), ContextMenuStrip = trayMenu, Visible = true };
            tray.DoubleClick += delegate { ShowFromTray(); };
        }

        private void OnStateChanged(object sender, EventArgs e)
        {
            if (WindowState == WindowState.Minimized) HideToTray();
            T<Button>("Maximize").Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        }

        private void HideToTray()
        {
            if (tray == null) return;
            Hide();
            if (hidToTray) return;
            hidToTray = true;
            tray.ShowBalloonTip(2500, "Croma está na bandeja", "Abra o ícone da bandeja para voltar ou trocar de perfil.", Forms.ToolTipIcon.Info);
        }

        private void ShowFromTray()
        {
            Show();
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
        }

        private void OnClosing(object sender, CancelEventArgs args)
        {
            commit.Stop(); poll.Stop();
            bool saved = SaveSettings();
            bool restored = RestoreDisplays();
            if (!saved || !restored && session != null)
            {
                var issue = !saved ? "As alterações mais recentes não foram salvas." : restoringError;
                if (MessageBox.Show(this, issue + "\n\nFechar o Croma mesmo assim?", "Croma", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                { lastSignature = null; poll.Start(); args.Cancel = true; return; }
            }
            SystemEvents.DisplaySettingsChanged -= DisplayChanged;
            var icon = tray.Icon; tray.Visible = false; tray.Dispose(); icon.Dispose(); trayMenu.Dispose();
        }

        internal void EndSession()
        {
            commit.Stop(); poll.Stop();
            SaveSettings(); RestoreDisplays();
        }

        public void Snapshot(string path, bool compact = false)
        {
            RenderSurface(root, path, compact ? MinimumWidth : DefaultWidth, compact ? MinimumHeight : DefaultHeight);
        }

        private static void RenderSurface(FrameworkElement surface, string path, int width, int height)
        {
            surface.Measure(new Size(width, height)); surface.Arrange(new Rect(0, 0, width, height)); surface.UpdateLayout();
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(surface);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using (var stream = File.Create(path)) encoder.Save(stream);
        }

        internal void VerifyUi()
        {
            if (preferences.Profiles.Any(p => p.Kind == "game") || T<StackPanel>("GameList").Children.Count != 1)
                throw new InvalidOperationException("Biblioteca inicial sem jogos fictícios");
            Choose(preferences.Profiles.Last());
            if (T<TextBlock>("ProfileTitle").Text != "Noturno" || sliders[3].Slider.Value != 20) throw new InvalidOperationException("Seleção de perfil");
            sliders[3].Slider.Value = 11;
            if (selected.Warmth != 11) throw new InvalidOperationException("Edição de temperatura");
            Reset();
            if (selected.HasTone || selected.Vibrance != 0 || sliders[1].Slider.Value != 100) throw new InvalidOperationException("Redefinição de ajustes");
            Choose(preferences.Profiles[0]);
            if (T<Button>("AddGame") == null || root.FindName("PreviewSurface") != null) throw new InvalidOperationException("Janela compacta e descoberta de jogos");
        }

        internal void SnapshotDialogs(string folder)
        {
            var installed = new GameCandidate { Name = "ROB RUN", Executable = "ROB RUN.exe", Source = "Steam" };
            var sample = new GameCatalog();
            sample.Installed.Add(installed);
            new GamePicker(root, sample).Snapshot(Path.Combine(folder, "adicionar.png"));
            new ProfileDialog(root, null, installed).Snapshot(Path.Combine(folder, "novo-perfil.png"));
            var profile = Profile.Create("ROB RUN", "game", installed.Executable, 0, 100, 0, 0);
            new ProfileDialog(root, profile, null).Snapshot(Path.Combine(folder, "editar.png"));
            var menu = MakeMenu(ProfileActions());
            RenderSurface(menu, Path.Combine(folder, "menu.png"), 192, 74);
        }

        private sealed class Adjustment { public Slider Slider; public Func<Profile, int> Get; }
    }
}
