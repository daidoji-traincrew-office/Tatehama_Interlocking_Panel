using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;

namespace Tatehama_Interlocking_Panel.Svg
{
    /// <summary>文字ごとの5×7パターンと未定義パターンを編集する。</summary>
    public sealed class NumberWindowPatternEditorWindow : Window
    {
        private const string FallbackItem = "[未定義文字]";
        private readonly NumberWindowCharacterPatterns patterns;
        private readonly ListBox characters = new() { MinWidth = 130, Margin = new Thickness(4) };
        private readonly TextBox characterInput = new() { Width = 100, Margin = new Thickness(4) };
        private readonly CheckBox[,] dots = new CheckBox[7, 5];
        private readonly TextBlock status = new() { Margin = new Thickness(4), TextWrapping = TextWrapping.Wrap };
        private bool refreshing;
        private string currentPath;

        /// <summary>編集内容が共用パターンへ反映された際に通知する。</summary>
        public event EventHandler PatternsChanged;

        /// <summary>指定パターンを直接編集するウィンドウを作る。</summary>
        public NumberWindowPatternEditorWindow(NumberWindowCharacterPatterns patterns = null, string path = null)
        {
            this.patterns = patterns ?? NumberWindowCharacterPatterns.Default;
            currentPath = path ?? NumberWindowCharacterPatterns.DefaultPath;
            Title = WindowTitle.Create("列番窓 文字パターン編集");
            Width = 540;
            Height = 490;
            WindowPositionStore.Track(this, () => "number-window-pattern-editor");
            MinWidth = 500;
            MinHeight = 450;
            var root = new DockPanel { Margin = new Thickness(8) };
            var toolbar = new StackPanel { Orientation = Orientation.Horizontal };
            toolbar.Children.Add(CreateButton("読み込み", LoadPatterns));
            toolbar.Children.Add(CreateButton("保存", SavePatterns));
            DockPanel.SetDock(toolbar, Dock.Top);
            root.Children.Add(toolbar);
            var footer = new StackPanel();
            footer.Children.Add(new TextBlock { Text = "点をクリックして切替。編集は表示用パターンへ即時反映。", Margin = new Thickness(4) });
            footer.Children.Add(status);
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);
            var listPanel = new DockPanel { Width = 155 };
            var addPanel = new StackPanel();
            addPanel.Children.Add(characterInput);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            buttons.Children.Add(CreateButton("追加", AddCharacter));
            buttons.Children.Add(CreateButton("削除", RemoveCharacter));
            addPanel.Children.Add(buttons);
            DockPanel.SetDock(addPanel, Dock.Bottom);
            listPanel.Children.Add(addPanel);
            listPanel.Children.Add(characters);
            DockPanel.SetDock(listPanel, Dock.Left);
            root.Children.Add(listPanel);
            var grid = new UniformGrid { Rows = 7, Columns = 5, Margin = new Thickness(12) };
            for (int row = 0; row < 7; row++)
                for (int column = 0; column < 5; column++)
                {
                    var dot = new CheckBox { Width = 28, Height = 28, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, LayoutTransform = new ScaleTransform(1.5, 1.5) };
                    dots[row, column] = dot;
                    dot.Checked += (_, _) => ApplyDots();
                    dot.Unchecked += (_, _) => ApplyDots();
                    grid.Children.Add(dot);
                }
            root.Children.Add(grid);
            Content = root;
            characters.SelectionChanged += (_, _) => ShowPattern();
            RefreshCharacters(FallbackItem);
            status.Text = currentPath;
        }

        /// <summary>例外を画面へ通知する操作ボタンを作る。</summary>
        private Button CreateButton(string text, Action action)
        {
            var button = new Button { Content = text, Margin = new Thickness(4), Padding = new Thickness(8, 4, 8, 4) };
            button.Click += (_, _) =>
            {
                try { action(); }
                catch (Exception exception) { MessageBox.Show(this, exception.Message, "文字パターン編集エラー", MessageBoxButton.OK, MessageBoxImage.Error); }
            };
            return button;
        }

        /// <summary>選択項目に対応する文字キー。未定義項目はnull。</summary>
        private string SelectedCharacter => characters.SelectedItem as string == FallbackItem ? null : characters.SelectedItem as string;

        /// <summary>登録文字を更新して選択を復元する。</summary>
        private void RefreshCharacters(string selected)
        {
            characters.ItemsSource = new[] { FallbackItem }.Concat(patterns.Characters).ToArray();
            characters.SelectedItem = selected;
            if (characters.SelectedIndex < 0) characters.SelectedIndex = 0;
        }

        /// <summary>選択文字を7行×5列のチェックへ表示する。</summary>
        private void ShowPattern()
        {
            refreshing = true;
            try
            {
                var rows = patterns.GetRows(SelectedCharacter);
                for (int row = 0; row < 7; row++)
                    for (int column = 0; column < 5; column++) dots[row, column].IsChecked = rows[row][column] == '1';
            }
            finally { refreshing = false; }
        }

        /// <summary>チェック状態を選択文字のパターンへ反映する。</summary>
        private void ApplyDots()
        {
            if (refreshing || characters.SelectedItem == null) return;
            var rows = new string[7];
            for (int row = 0; row < 7; row++)
            {
                var values = new char[5];
                for (int column = 0; column < 5; column++) values[column] = dots[row, column].IsChecked == true ? '1' : '0';
                rows[row] = new string(values);
            }
            patterns.SetRows(SelectedCharacter, rows);
            PatternsChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>新しい1文字を消灯パターンで追加する。</summary>
        private void AddCharacter()
        {
            string character = characterInput.Text;
            if (patterns.Characters.Contains(character)) throw new InvalidDataException("その文字は登録済みです。");
            patterns.SetRows(character, Enumerable.Repeat("00000", 7).ToArray());
            RefreshCharacters(character);
            PatternsChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>選択中の登録文字を削除する。未定義パターンは保持する。</summary>
        private void RemoveCharacter()
        {
            if (SelectedCharacter == null) return;
            patterns.Remove(SelectedCharacter);
            RefreshCharacters(FallbackItem);
            PatternsChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>検証に成功したJSONを読み込み、選択表示を更新する。</summary>
        private void LoadPatterns()
        {
            var dialog = new OpenFileDialog { Filter = "JSONファイル (*.json)|*.json", FileName = currentPath, CheckFileExists = true };
            if (dialog.ShowDialog(this) != true) return;
            patterns.Load(dialog.FileName);
            currentPath = dialog.FileName;
            RefreshCharacters(FallbackItem);
            status.Text = currentPath;
            PatternsChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>編集済みパターンをJSONへ原子的に保存する。</summary>
        private void SavePatterns()
        {
            var dialog = new SaveFileDialog { Filter = "JSONファイル (*.json)|*.json", FileName = currentPath, AddExtension = true, DefaultExt = ".json" };
            if (dialog.ShowDialog(this) != true) return;
            patterns.Save(dialog.FileName);
            currentPath = dialog.FileName;
            status.Text = "保存済み " + currentPath;
        }
    }
}
