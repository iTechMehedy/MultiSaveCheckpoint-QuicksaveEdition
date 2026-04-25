using System;
using System.Linq;
using System.Reflection;
using MultiSaveCheckpointQuicksaveEdition.Infrastructure;
using StardewModdingAPI;

namespace MultiSaveCheckpointQuicksaveEdition.Services;

internal sealed class ModIntegrationManager
{
    private readonly IModHelper helper;
    private readonly Action<object, ISavedEventArgs> onQuickSaveSaved;
    private readonly Action<object, ILoadedEventArgs> onQuickSaveLoaded;

    private IQuickSaveApi? quickSaveApi;

    public ModIntegrationManager(
        IModHelper helper,
        Action<object, ISavedEventArgs> onQuickSaveSaved,
        Action<object, ILoadedEventArgs> onQuickSaveLoaded)
    {
        this.helper = helper;
        this.onQuickSaveSaved = onQuickSaveSaved;
        this.onQuickSaveLoaded = onQuickSaveLoaded;
    }

    public IQuickSaveApi? QuickSaveApi => this.quickSaveApi;
    public MethodInfo? MultiSaveBackupMethod { get; private set; }

    public void ResolveAll()
    {
        this.ResolveQuickSaveApi();
        this.ResolveMultiSaveBackupHook();
    }

    public bool IsGmcmLoaded() => this.IsModLoaded(ModConstants.GmcmUniqueId);
    public bool IsQuickSaveLoaded() => this.IsModLoaded(ModConstants.QuickSaveUniqueId);
    public bool IsMultiSaveLoaded() => this.IsModLoaded(ModConstants.MultiSaveUniqueId);
    public bool IsStandardEditionLoaded() => this.IsModLoaded(ModConstants.StandardEditionUniqueId);

    private bool IsModLoaded(string uniqueId)
    {
        return this.helper.ModRegistry.Get(uniqueId) is not null;
    }

    private void ResolveQuickSaveApi()
    {
        IQuickSaveApi? resolvedApi = this.helper.ModRegistry.GetApi<IQuickSaveApi>(ModConstants.QuickSaveUniqueId);
        if (ReferenceEquals(resolvedApi, this.quickSaveApi))
            return;

        this.UnsubscribeQuickSaveEvents(this.quickSaveApi);
        this.quickSaveApi = resolvedApi;
        this.SubscribeQuickSaveEvents(this.quickSaveApi);
    }

    private void ResolveMultiSaveBackupHook()
    {
        Type? multiSaveType = AppDomain.CurrentDomain
            .GetAssemblies()
            .Select(assembly => assembly.GetType(ModConstants.MultiSaveTypeName, throwOnError: false))
            .FirstOrDefault(type => type is not null);

        this.MultiSaveBackupMethod = multiSaveType?.GetMethod("SaveBackup", BindingFlags.NonPublic | BindingFlags.Static);
    }

    private void SubscribeQuickSaveEvents(IQuickSaveApi? api)
    {
        if (api is null)
            return;

        api.SavedEvent += this.HandleQuickSaveSaved;
        api.LoadedEvent += this.HandleQuickSaveLoaded;
    }

    private void UnsubscribeQuickSaveEvents(IQuickSaveApi? api)
    {
        if (api is null)
            return;

        api.SavedEvent -= this.HandleQuickSaveSaved;
        api.LoadedEvent -= this.HandleQuickSaveLoaded;
    }

    private void HandleQuickSaveSaved(object sender, ISavedEventArgs e)
    {
        this.onQuickSaveSaved(sender, e);
    }

    private void HandleQuickSaveLoaded(object sender, ILoadedEventArgs e)
    {
        this.onQuickSaveLoaded(sender, e);
    }
}
