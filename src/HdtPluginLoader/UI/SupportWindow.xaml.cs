using System.Runtime.InteropServices;
using System.Windows;
using static HdtPluginLoader.Core.AppLocalization;

namespace HdtPluginLoader.UI
{
    internal partial class SupportWindow : Window
    {
        public SupportWindow()
        {
            InitializeComponent();
            MaxWidth = SystemParameters.WorkArea.Width;
            MaxHeight = SystemParameters.WorkArea.Height;
            Title = "HDT Plugin Loader — " + T("Поддержать", "Donate");
            Heading.Text = T("Поддержать разработку", "Support development");
            Intro.Text = T("Откройте Boosty или отсканируйте QR-код для перевода USDT в сети TON.",
                "Open Boosty or scan the wallet QR code to send USDT on the TON network.");
            SupportText.Text = T("Открыть Boosty", "Open Boosty");
            WalletButton.ToolTip = T("Скопировать адрес кошелька", "Copy wallet address");
            CopyButton.Content = T("Копировать", "Copy address");
            CloseButton.Content = T("Закрыть", "Close");
        }

        private void OpenBoosty(object sender, RoutedEventArgs e) =>
            LauncherWindow.OpenUrl("https://boosty.to/numbereleven");

        private void CopyWallet(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(Address.Text);
                CopyButton.Content = T("Скопировано", "Copied");
            }
            catch (ExternalException)
            {
                Address.Focus();
                Address.SelectAll();
                CopyButton.Content = T("Нажмите Ctrl+C", "Press Ctrl+C");
            }
        }
    }
}
