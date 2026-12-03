using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Threading;
using EdilManager.Desktop.Services;
using EdilManager.Desktop.ViewModels;
using EdilManager.Infrastructure.Persistence;
using EdilManager.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EdilManager.Desktop;

public partial class App : Application
{
    private ServiceProvider? _services;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var it = Formats.Italian;
        CultureInfo.DefaultThreadCurrentCulture = it;
        CultureInfo.DefaultThreadCurrentUICulture = it;
        Thread.CurrentThread.CurrentCulture = it;
        Thread.CurrentThread.CurrentUICulture = it;
        FrameworkElement.LanguageProperty.OverrideMetadata(
            typeof(FrameworkElement), new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(it.IetfLanguageTag)));

        DispatcherUnhandledException += OnUnhandledException;

        try
        {
            _services = BuildServices();
            PrepareDatabase(_services.GetRequiredService<IDbContextFactory<ApplicationDbContext>>());
        }
        catch (Exception ex)
        {
            AppLog.Error("Avvio fallito", ex);
            MessageBox.Show($"Impossibile avviare EdilManager.\n\n{ex.Message}\n\nDettagli in: {AppPaths.ErrorLogFile}",
                "EdilManager", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        AppLog.Trace($"Avvio EdilManager {AppInfo.Version}");
        var window = _services.GetRequiredService<MainWindow>();
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _services?.Dispose();
        base.OnExit(e);
    }

    private static ServiceProvider BuildServices()
    {
        var sc = new ServiceCollection();

        sc.AddDbContextFactory<ApplicationDbContext>(o => o.UseSqlite($"Data Source={AppPaths.DatabasePath}"));
        sc.AddSingleton<DipendenteService>();
        sc.AddSingleton<PresenzaService>();
        sc.AddSingleton(new ImpostazioniService(Path.Combine(AppPaths.DataDirectory, "settings.json")));
        sc.AddSingleton<ArchivioFatture>();
        sc.AddSingleton(new ScartiService(AppPaths.ScartiDirectory));
        sc.AddSingleton<CantiereService>();
        sc.AddSingleton<FornitoreService>();
        sc.AddSingleton<ContattoService>();
        sc.AddSingleton<PostaService>();
        sc.AddSingleton<AziendaService>();
        sc.AddSingleton<FatturaService>();
        sc.AddSingleton<EsportaFattureService>();
        sc.AddSingleton<DashboardService>();
        sc.AddSingleton(sp => new ResetDatiService(sp.GetRequiredService<IDbContextFactory<ApplicationDbContext>>(),
            AppPaths.DatabasePath, AppPaths.BackupDirectory));

        sc.AddSingleton<DialogService>();
        sc.AddSingleton<StatoFatture>();
        sc.AddSingleton<CantiereFatture>();
        sc.AddSingleton<DetailOpener>();
        sc.AddSingleton<UpdateService>();
        sc.AddSingleton<MainViewModel>();
        sc.AddSingleton<INavigationService>(sp => sp.GetRequiredService<MainViewModel>());
        sc.AddTransient<DashboardViewModel>();
        sc.AddTransient<DipendentiViewModel>();
        sc.AddTransient<FattureViewModel>();
        sc.AddTransient<PresenzeViewModel>();
        sc.AddTransient<FornitoriViewModel>();
        sc.AddTransient<ContattiViewModel>();
        sc.AddTransient<ScartiViewModel>();
        sc.AddTransient<EmesseViewModel>();        sc.AddTransient<ImpostazioniViewModel>();
        sc.AddTransient<CantieriViewModel>();
        sc.AddSingleton<MainWindow>();

        return sc.BuildServiceProvider();
    }

    private static void PrepareDatabase(IDbContextFactory<ApplicationDbContext> factory)
    {
        Directory.CreateDirectory(AppPaths.DataDirectory);

        using var db = factory.CreateDbContext();
        if (File.Exists(AppPaths.DatabasePath) && db.Database.GetPendingMigrations().Any())
            BackupDatabase(db);

        db.Database.Migrate();
    }

    // Prima di cambiare lo schema salva una copia del database e conserva le ultime 5.
    // La copia si fa con VACUUM INTO, come in ResetDatiService, e non con File.Copy: il database è in modalità WAL e i dati più recenti
    // (a volte anche tutto lo schema) possono stare ancora nel file -wal, che copiando il solo file principale non si porta dietro.
    private static void BackupDatabase(ApplicationDbContext db)
    {
        Directory.CreateDirectory(AppPaths.BackupDirectory);
        var marca = $"edilmanager-{DateTime.Now:yyyyMMdd-HHmmss}";
        var target = Path.Combine(AppPaths.BackupDirectory, marca + ".db");
        // VACUUM INTO non sovrascrive: due avvii nello stesso secondo non devono fallire.
        for (var n = 2; File.Exists(target); n++) target = Path.Combine(AppPaths.BackupDirectory, $"{marca}-{n}.db");
        db.Database.ExecuteSqlRaw("VACUUM INTO {0}", target);

        foreach (var old in new DirectoryInfo(AppPaths.BackupDirectory).GetFiles("edilmanager-*.db")
                     .OrderByDescending(f => f.LastWriteTimeUtc).Skip(5))
            old.Delete();
    }

    private static void OnUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Error("Errore non gestito", e.Exception);
        MessageBox.Show($"Si è verificato un errore imprevisto.\n\n{e.Exception.Message}",
            "EdilManager", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}
