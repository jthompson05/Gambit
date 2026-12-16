using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace Gambit.Services;

/// <summary>
/// Mica, Mica Alt or Acrylic, like WinUI's MicaBackdrop / DesktopAcrylicBackdrop, except that
/// Gambit decides when it looks "active". The page runs in its own window, so clicking into
/// it deactivates Gambit's main window; without this the backdrop would fall back to its
/// flat inactive color whenever you're using the page.
/// </summary>
public sealed class SteadyBackdrop : SystemBackdrop
{
    private readonly string _kind;
    private readonly SystemBackdropConfiguration _config = new() { IsInputActive = true };
    private MicaController? _mica;
    private DesktopAcrylicController? _acrylic;

    /// <param name="kind">"Mica", "MicaAlt" or "Acrylic".</param>
    public SteadyBackdrop(string kind) => _kind = kind;

    public bool IsInputActive
    {
        get => _config.IsInputActive;
        set => _config.IsInputActive = value;
    }

    public void SetTheme(ElementTheme theme) => _config.Theme = theme switch
    {
        ElementTheme.Light => SystemBackdropTheme.Light,
        ElementTheme.Dark => SystemBackdropTheme.Dark,
        _ => SystemBackdropTheme.Default,
    };

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);
        if (_kind == "Acrylic")
        {
            _acrylic = new DesktopAcrylicController();
            _acrylic.AddSystemBackdropTarget(connectedTarget);
            _acrylic.SetSystemBackdropConfiguration(_config);
        }
        else
        {
            _mica = new MicaController { Kind = _kind == "MicaAlt" ? MicaKind.BaseAlt : MicaKind.Base };
            _mica.AddSystemBackdropTarget(connectedTarget);
            _mica.SetSystemBackdropConfiguration(_config);
        }
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        base.OnTargetDisconnected(disconnectedTarget);
        _mica?.RemoveSystemBackdropTarget(disconnectedTarget);
        _mica?.Dispose();
        _mica = null;
        _acrylic?.RemoveSystemBackdropTarget(disconnectedTarget);
        _acrylic?.Dispose();
        _acrylic = null;
    }
}
