using System;
using System.Collections.Generic;
using System.Windows;
using HdtPluginLoader.Core;
using static HdtPluginLoader.Core.AppLocalization;

namespace HdtPluginLoader.UI
{
    internal partial class UnblockWindow : Window
    {
        private UnblockWindow(IReadOnlyList<string> files)
        {
            InitializeComponent();
            Heading.Text = T("Windows заблокировала файлы лаунчера", "Windows blocked the loader files");
            Details.Text = T(
                "Без этих файлов меню PLUGINS может не появиться. Файлы проверены и соответствуют этой сборке. Разблокируйте их, только если доверяете источнику загрузки.",
                "The PLUGINS menu may be missing without these files. They match this build. Only unblock them if you trust the download source.");
            Files.Text = string.Join(Environment.NewLine, files);
            Unblock.Content = T("Разблокировать и запустить", "Unblock and launch");
            Cancel.Content = T("Отмена", "Cancel");
        }

        internal static bool Prepare(string directory, Window owner = null) =>
            LoaderFileCheck.Prepare(directory, files =>
            {
                var window = new UnblockWindow(files);
                if (owner != null)
                {
                    window.Owner = owner;
                    window.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                }
                return window.ShowDialog() == true;
            });

        private void OnConfirm(object sender, RoutedEventArgs e) => DialogResult = true;
    }
}
