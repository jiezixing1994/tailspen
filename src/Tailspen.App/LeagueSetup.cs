using System.Diagnostics;
using System.IO;
using System.Windows;
using Microsoft.Win32;
using Tailspen.Core;

namespace Tailspen.App;

/// <summary>Turns on the connection in League's own settings file, after asking.</summary>
internal static class LeagueSetup
{
    private static readonly string[] Programs = ["LeagueClient", "LeagueClientUx", "League of Legends"];

    /// <returns>True if League will share its replay clock from now on.</returns>
    public static bool TurnOn(Window owner)
    {
        try
        {
            string? folder = Find();
            if (folder is null)
            {
                Say(owner, "League was not found in its usual place. Please choose its folder next. It is the one with LeagueClient.exe in it.");
                var dialog = new OpenFolderDialog { Title = "Choose the League of Legends folder" };
                if (dialog.ShowDialog(owner) != true) return false;
                folder = dialog.FolderName;
            }
            string file = LeagueConfig.FileIn(folder);
            if (!File.Exists(file))
            {
                Say(owner, $"League's settings were not found in\n{file}\n\nStart one game or replay first, so League creates them.");
                return false;
            }
            if (LeagueConfig.IsOn(File.ReadAllText(file))) return true;
            if (IsRunning())
            {
                Say(owner, "Please close League completely first, then press the button again. League would undo the change when it closes.");
                return false;
            }
            if (MessageBox.Show(owner, $"tailspen will add one line to League's settings, the one Riot documents for replay tools:\n\nEnableReplayApi=1\n\nin {file}\n\nA copy of the file is kept beside it. Continue?",
                    "tailspen", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return false;
            LeagueConfig.EnableIn(file);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Write("Could not change League's settings: " + e);
            Say(owner, "League's settings could not be changed.\n\n" + e.Message);
            return false;
        }
    }

    private static void Say(Window owner, string text) => MessageBox.Show(owner, text, "tailspen");

    private static bool IsRunning() => Programs.Any(name => Process.GetProcessesByName(name).Length > 0);

    private static string? Find()
    {
        string record = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            @"Riot Games\Metadata\league_of_legends.live\league_of_legends.live.product_settings.yaml");
        string? recorded = File.Exists(record) ? LeagueConfig.FolderFrom(File.ReadAllText(record)) : null;
        return new[] { recorded, @"C:\Riot Games\League of Legends" }.FirstOrDefault(f => f is not null && File.Exists(LeagueConfig.FileIn(f)));
    }
}
