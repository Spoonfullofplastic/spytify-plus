using System;
using System.Configuration;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using EspionSpotify.Properties;

namespace EspionSpotify
{
    // The WinForms entry point (Main) was removed when the UI moved to WPF; the WPF
    // App owns startup now. This retains the shared exception reporter used across the
    // engine (Recorder, EncodeService) and wired up by the WPF App's exception handlers.
    internal static class Program
    {
        // Creates the error message and displays it. The remote exception-mailer service was
        // removed so a crash never phones home: the report is shown locally and can be copied
        // to the clipboard or posted to GitHub manually.
        internal static void ReportException(Exception ex)
        {
            string details = null;
            try
            {
                var settings = new StringBuilder();
                foreach (SettingsProperty setting in Settings.Default.Properties)
                {
                    if (setting.Name == nameof(Settings.Default.app_console_logs)) continue;

                    var isSecret = new[]
                    {
                        nameof(Settings.Default.app_spotify_api_client_id),
                        nameof(Settings.Default.app_spotify_api_client_secret)
                    }.Contains(setting.Name);

                    var value = Settings.Default[setting.Name].ToString();
                    var secretValue = isSecret && !string.IsNullOrEmpty(value)
                        ? value.Substring(0, Math.Min(value.Length, 4)).PadRight(28, '*')
                        : value;

                    settings.AppendLine($"{setting.Name}: {secretValue}");
                }

                details =
                    $"Version: {Application.ProductVersion}" + Environment.NewLine + Environment.NewLine +
                    "Error message:" + Environment.NewLine +
                    ex.Message + Environment.NewLine + Environment.NewLine +
                    "Stack trace:" + Environment.NewLine +
                    ex + Environment.NewLine + Environment.NewLine +
                    "Console logs:" + Environment.NewLine +
                    string.Join("\n", Settings.Default.app_console_logs.Split(';')) + Environment.NewLine +
                    Environment.NewLine +
                    "Settings:" + Environment.NewLine +
                    settings;
            }
            catch
            {
                // ignored
            }

            MessageBox.Show(
                "An unexpected error occurred. You can copy the details below and report the " +
                "problem to the project (it is never sent automatically)." + Environment.NewLine +
                Environment.NewLine +
                (details ?? ex.ToString()),
                "Spytify+ - Exception Report",
                MessageBoxButtons.OK,
                MessageBoxIcon.Warning);
        }
    }
}