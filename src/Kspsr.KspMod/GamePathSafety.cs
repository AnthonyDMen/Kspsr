using System;
using System.IO;

namespace Kspsr.KspMod
{
    internal static class GamePathSafety
    {
        public static string ValidateDataDirectory(string dataPath)
        {
            try
            {
                // Stock KSP loads saves through Application.dataPath + "/../".
                // Mono File.Exists follows a directory symlink before '..', while
                // ConfigNode's normalized save path uses the sibling saves folder.
                if ((File.GetAttributes(dataPath) & FileAttributes.ReparsePoint) != 0)
                    return "KSP_Data is a directory link. Stock KSP cannot reliably reload saves in this layout. " +
                        "Quit KSP and use a real local KSP_Data directory before starting a run.";
                return null;
            }
            catch (Exception exception) { return "Cannot verify KSP data directory: " + exception.Message; }
        }
    }
}
