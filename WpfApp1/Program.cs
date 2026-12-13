using System.Windows;
using GoPresenter.Views;

namespace GoPresenter;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--preview-host")
            return RunPreviewHost(args[1]);
        var application = new App();
        application.InitializeComponent();
        return application.Run();
    }

    internal static int RunPreviewHost(string pipeName)
    {
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        application.Resources.MergedDictionaries.Add(Helpers.ConsoleAppearance.CreateResources());
        Helpers.AppIdentity.Initialize();
        application.Startup += async (_, _) => await MultiviewProcessHost.RunAsync(application, pipeName);
        return application.Run();
    }
}
