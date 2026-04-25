using StardewModdingAPI;

namespace MultiSaveCheckpointQuickSaveEdition;

public interface IQuickSaveApi
{
    public event SavedDelegate SavedEvent;
    public event LoadedDelegate LoadedEvent;
    public bool IsSaving { get; }
    public bool IsLoading { get; }

    public bool TrySave(IManifest requester, string? saveFileName = null);
    public bool TryLoad(IManifest requester, string? saveFileName = null);

    public delegate void SavedDelegate(object sender, ISavedEventArgs e);
    public delegate void LoadedDelegate(object sender, ILoadedEventArgs e);
}

public interface ISavedEventArgs { }
public interface ILoadedEventArgs { }
