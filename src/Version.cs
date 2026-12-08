// The one place the version lives; Bosun.exe and BosunSetup.exe are both built with this file.

using System.Reflection;

[assembly: AssemblyVersion(BosunVersion.Text + ".0")]
[assembly: AssemblyFileVersion(BosunVersion.Text + ".0")]

static class BosunVersion
{
    public const string Text = "0.0.58";
}
