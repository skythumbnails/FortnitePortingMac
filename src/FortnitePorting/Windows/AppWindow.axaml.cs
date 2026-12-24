using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using FortnitePorting.Application;
using FortnitePorting.Controls.Navigation.Sidebar;
using FortnitePorting.Framework;
using FortnitePorting.Services;
using FortnitePorting.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using AppWindowModel = FortnitePorting.WindowModels.AppWindowModel;

namespace FortnitePorting.Windows;

public partial class AppWindow : WindowBase<AppWindowModel>
{
    private readonly CommandPaletteViewModel _commandPalette;

    public AppWindow() : base(initializeWindowModel: false)
    {
        _commandPalette = AppServices.Services.GetRequiredService<CommandPaletteViewModel>();

        InitializeComponent();
        DataContext = WindowModel;
        
        Navigation.App.Initialize(Sidebar, ContentHost);
        
        KeyDownEvent.AddClassHandler<TopLevel>((sender, args) => BlackHole.HandleKey(args.Key), handledEventsToo: true);
        AddHandler(KeyDownEvent, OnGlobalKeyDown, RoutingStrategies.Tunnel, handledEventsToo: true);

        WindowModel.SupaBase.LevelUp += (sender, level) =>
        {
            TaskService.RunDispatcher(async () => await LevelUpOverlay.ShowLevelUp(level));
        };

        // Hide the custom Windows-style minimize/maximize/close buttons on macOS — the native
        // traffic-light controls are enabled by WindowBase.OnInitialized. Also push the sidebar
        // header down so the FP logo / "Fortnite Porting" title clear the native traffic lights
        // that sit in the top-left of the extended title bar.
        if (OperatingSystem.IsMacOS())
        {
            WindowsChromeButtons.IsVisible = false;
            SidebarHeader.Margin = new Thickness(0, 28, 0, 0);
            CommandPaletteShortcut.Text = "⌘K";
        }
    }

    private void OnGlobalKeyDown(object? sender, KeyEventArgs e)
    {
        if (e is not { Key: Key.K, KeyModifiers: KeyModifiers.Control or KeyModifiers.Meta }) // (Meta: Cmd+K on macOS)
            return;

        if (!AppSettings.Installation.FinishedSetup)
            return;

        _commandPalette.Toggle();
        e.Handled = true;
    }

    private void OnSidebarItemSelected(object? sender, SidebarItemSelectedArgs args)
    {
        if (!AppSettings.Installation.FinishedSetup) return;

        Navigation.App.Open(args.Tag);
    }

    private void OnHelpPressed(object? sender, EventArgs e)
    {
        App.Launch(Globals.DOCS_URL);
    }

    private void OnCommandPaletteClick(object? sender, PointerPressedEventArgs e)
    {
        _commandPalette.Open();
        e.Handled = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);

        App.Lifetime.Shutdown();
    }
}