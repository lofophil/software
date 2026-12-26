using System.Net.NetworkInformation;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using OmniDeck.App.Shell;

namespace OmniDeck.App.Workspaces;

/// <summary>
/// Knows whether the computer is offline, without contacting any server: Windows reports its network adapters,
/// and a page that fails with "disconnected" catches the cases where only a virtual adapter is left.
/// </summary>
public sealed class NetworkState
{
    private readonly Dispatcher _dispatcher = Application.Current.Dispatcher;
    private readonly Func<bool> _hasAdapter;
    private bool _pageSawNoNetwork;

    internal NetworkState(Func<bool>? hasAdapter = null)
    {
        _hasAdapter = hasAdapter ?? NetworkInterface.GetIsNetworkAvailable;
        IsOffline = !_hasAdapter();
        NetworkChange.NetworkAvailabilityChanged += (_, _) => _dispatcher.InvokeAsync(AdaptersChanged);
        NetworkChange.NetworkAddressChanged += (_, _) => _dispatcher.InvokeAsync(AdaptersChanged);
    }

    public bool IsOffline { get; private set; }

    public event Action? Changed;

    internal void AdaptersChanged()
    {
        _pageSawNoNetwork = false; // something changed, so the page's experience no longer counts
        Update();
    }

    internal void PageSawNoNetwork()
    {
        _pageSawNoNetwork = true;
        Update();
    }

    internal void PageLoaded()
    {
        if (!_pageSawNoNetwork) return;
        _pageSawNoNetwork = false;
        Update();
    }

    private void Update()
    {
        var offline = _pageSawNoNetwork || !_hasAdapter();
        if (offline == IsOffline) return;
        IsOffline = offline;
        Changed?.Invoke();
    }
}

internal static class NetworkStates
{
    private static readonly ConditionalWeakTable<AppServices, NetworkState> All = [];

    public static NetworkState Network(this AppServices services) => All.GetValue(services, _ => new NetworkState());

    /// <summary>For tests: a network that can be switched off.</summary>
    internal static void UseNetwork(this AppServices services, NetworkState state) => All.AddOrUpdate(services, state);
}
