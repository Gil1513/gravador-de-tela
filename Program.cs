namespace GravadorTela;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        // Modo de autoteste (linha de comando): GravadorTela.exe --selftest <segundos> <tela> <modo> [pid] [saida.mp4]
        if (args.Length > 0 && args[0] == "--selftest") { SelfTest.Run(args); return; }
        if (args.Length > 0 && args[0] == "--hidetest") { SelfTest.HideTest(args[1]); return; }
        if (args.Length > 0 && args[0] == "--playtone") { SelfTest.PlayTone(args[1], int.Parse(args[2])); return; }
        if (args.Length > 0 && args[0] == "--subtest") { SelfTest.SubTest(args[1], int.Parse(args[2]), args[3], args[4]); return; }
        if (args.Length > 0 && args[0] == "--camtest") { SelfTest.CamTest(args[1]); return; }
        if (args.Length > 0 && args[0] == "--edittest") { SelfTest.EditTest(args[1], args[2]); return; }
        if (args.Length > 0 && args[0] == "--giftest") { SelfTest.GifTest(args[1], args[2]); return; }
        if (args.Length > 0 && args[0] == "--cuttest") { SelfTest.CutTest(args[1], args[2]); return; }
        SilentRouting.RecoverAfterCrash();
        Application.Run(new MainForm(args.Length > 0 && File.Exists(args[0]) ? args[0] : null));
    }
}
