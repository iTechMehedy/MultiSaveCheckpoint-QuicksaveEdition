using System;
using System.Linq;
using System.Reflection;
using MultiSaveCheckpoint.Infrastructure;
using StardewModdingAPI;

namespace MultiSaveCheckpoint.Services;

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

    public bool IsGmcmLoaded()
    {
        return this.helper.ModRegistry.Get(ModConstants.GmcmUniqueId) is not null;
    }

    public bool IsQuickSaveLoaded()
    {
        return this.helper.ModRegistry.Get(ModConstants.QuickSaveUniqueId) is not null;
    }

    public bool IsMultiSaveLoaded()
    {
        return this.helper.ModRegistry.Get(ModConstants.MultiSaveUniqueId) is not null;
    }

    private void ResolveQuickSaveApi()
    {
        IQuickSaveApi? newApi = this.helper.ModRegistry.GetApi<IQuickSaveApi>(ModConstants.QuickSaveUniqueId);
        if (ReferenceEquals(newApi, this.quickSaveApi))
            return;

        if (this.quickSaveApi is not null)
        {
            this.quickSaveApi.SavedEvent -= this.HandleQuickSaveSaved;
            this.quickSaveApi.LoadedEvent -= this.HandleQuickSaveLoaded;
        }

        this.quickSaveApi = newApi;

        if (this.quickSaveApi is not null)
        {
            this.quickSaveApi.SavedEvent += this.HandleQuickSaveSaved;
            this.quickSaveApi.LoadedEvent += this.HandleQuickSaveLoaded;
        }
    }

    private void ResolveMultiSaveBackupHook()
    {
        Type? multiSaveType = AppDomain.CurrentDomain
            .GetAssemblies()
            .Select(assembly => assembly.GetType(ModConstants.MultiSaveTypeName, throwOnError: false))
            .FirstOrDefault(type => type is not null);

        this.MultiSaveBackupMethod = multiSaveType?.GetMethod("SaveBackup", BindingFlags.NonPublic | BindingFlags.Static);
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
