using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;

namespace Croma
{
    internal sealed class ProfileDialog : AppDialog
    {
        private readonly TextBox name, executable;
        private readonly StackPanel executableArea;
        private readonly TextBlock error, description;
        private readonly Profile original;
        private readonly Button gameButton, modeButton;
        private bool game;
        public Profile Result { get; private set; }

        public ProfileDialog(Grid styles, Profile existing, GameCandidate suggestion)
            : base(styles, existing != null ? "Editar perfil" : suggestion != null ? "Novo perfil de jogo" : "Nova situação", 472)
        {
            original = existing;
            game = existing == null ? suggestion != null : existing.Kind == "game";
            var body = new StackPanel { Margin = new Thickness(24, 20, 24, 20) };
            AddHeading(body, Title);
            description = Caption("", new Thickness(0, 4, 0, 20));
            body.Children.Add(description);
            body.Children.Add(Label("Nome do perfil"));
            name = Input("Nome do perfil", existing != null ? existing.Name : suggestion == null ? "" : suggestion.Name, 60);
            body.Children.Add(name);

            if (existing != null)
            {
                var typeLabel = Label("Tipo de perfil");
                typeLabel.Margin = new Thickness(0, 16, 0, 8);
                body.Children.Add(typeLabel);
                var choices = new UniformGrid { Columns = 2 };
                gameButton = ActionButton("Jogo", "Button");
                gameButton.Margin = new Thickness(0, 0, 4, 0);
                modeButton = ActionButton("Situação", "Button");
                modeButton.Margin = new Thickness(4, 0, 0, 0);
                gameButton.Click += delegate { ChangeKind(true); };
                modeButton.Click += delegate { ChangeKind(false); };
                choices.Children.Add(gameButton);
                choices.Children.Add(modeButton);
                body.Children.Add(choices);
            }

            executableArea = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
            executableArea.Children.Add(Label("Executável do jogo"));
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            executable = Input("Executável do jogo", existing != null ? existing.Executable : suggestion == null ? "" : suggestion.Executable, 1024);
            row.Children.Add(executable);
            var browse = ActionButton("Buscar .exe", "Button");
            browse.Margin = new Thickness(8, 0, 0, 0);
            browse.Click += delegate
            {
                var dialog = new OpenFileDialog { Title = "Selecione o executável do jogo", Filter = "Executável (*.exe)|*.exe", CheckFileExists = true };
                string path = Profile.CleanExecutable(executable.Text);
                string location = Path.IsPathRooted(path) ? Path.GetDirectoryName(path) : suggestion == null ? null : suggestion.Folder;
                if (Directory.Exists(location)) dialog.InitialDirectory = location;
                if (dialog.ShowDialog(this) == true)
                {
                    executable.Text = dialog.FileName;
                    if (String.IsNullOrWhiteSpace(name.Text)) name.Text = GameCatalog.DisplayName(Path.GetFileNameWithoutExtension(dialog.FileName));
                }
            };
            Grid.SetColumn(browse, 1);
            row.Children.Add(browse);
            executableArea.Children.Add(row);
            executableArea.Children.Add(Caption(suggestion != null && suggestion.Source == "Steam" && !suggestion.Running
                ? "Confira o executável antes de criar o perfil" : "Use o nome do .exe ou o caminho completo", new Thickness(0, 8, 0, 0)));
            body.Children.Add(executableArea);

            error = Caption("", new Thickness(0, 12, 0, 0));
            error.Foreground = MainWindow.ColorBrush("#F2B6AC");
            error.Visibility = Visibility.Collapsed;
            body.Children.Add(error);
            ChangeKind(game);
            SetBody(body, existing == null ? "Criar perfil" : "Salvar perfil", Accept);
            Loaded += delegate { name.Focus(); name.SelectAll(); };
        }

        private void ChangeKind(bool isGame)
        {
            game = isGame;
            executableArea.Visibility = game ? Visibility.Visible : Visibility.Collapsed;
            description.Text = game ? "Ative os ajustes quando o jogo estiver em primeiro plano" : "Salve ajustes para aplicar manualmente";
            if (gameButton != null) { SetSegment(gameButton, game); SetSegment(modeButton, !game); }
        }

        private void Accept()
        {
            var candidate = original == null ? Profile.Create("", "mode", "", 0, 100, 0, 0) : original.Copy();
            candidate.Name = name.Text;
            candidate.Kind = game ? "game" : "mode";
            candidate.Executable = executable.Text;
            try { candidate.Normalize(); }
            catch (InvalidDataException ex) { error.Text = ex.Message; error.Visibility = Visibility.Visible; return; }
            Result = candidate;
            DialogResult = true;
        }
    }
}
