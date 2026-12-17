using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Channels;
using Mono.Nat;

namespace Nitrox.Server.Subnautica.Services;

/// <summary>
///     Uses <see cref="SubnauticaServerOptions" /> to automatically open server listening port on network router via
///     <a href="https://en.wikipedia.org/wiki/Universal_Plug_and_Play">UPnP</a>, and opens it again if the router forgets it (e.g. after a restart).
/// </summary>
/// <remarks>
///     By port forwarding, incoming connections will be forwarded to the host machine running the game server.<br /><br />
///     <b>Trivia</b>: Routers are by default configured to block incoming connections coming from WAN, for security.
/// </remarks>
internal class PortForwardService(IOptionsMonitor<SubnauticaServerOptions> optionsProvider, ILogger<PortForwardService> logger) : BackgroundService
{
    private static readonly TimeSpan checkInterval = TimeSpan.FromMinutes(2);

    private readonly string portMappingDescription = $"Nitrox server with process id {Environment.ProcessId}";
    private readonly ILogger<PortForwardService> logger = logger;
    /// <summary>
    ///     Ports this service tried to open. The value is true if the router confirmed it: only those are checked afterwards, others
    ///     (no UPnP, forwarded by hand, ...) would be reported as closed each time.
    /// </summary>
    private readonly ConcurrentDictionary<ushort, bool> openedPorts = [];
    private readonly HashSet<ushort> lostPorts = [];
    private readonly IOptionsMonitor<SubnauticaServerOptions> optionsProvider = optionsProvider;

    private readonly Channel<PortForwardAction> portForwardChannel = Channel.CreateBounded<PortForwardAction>(new BoundedChannelOptions(10)
    {
        AllowSynchronousContinuations = false,
        FullMode = BoundedChannelFullMode.DropOldest,
        SingleReader = true,
        SingleWriter = true
    });

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        ListenForOptionsChange();
        await QueueInitialPortOpenAsync();

        try
        {
            using PeriodicTimer checkTimer = new(checkInterval);
            Task<bool> nextAction = portForwardChannel.Reader.WaitToReadAsync(stoppingToken).AsTask();
            Task<bool> nextCheck = checkTimer.WaitForNextTickAsync(stoppingToken).AsTask();
            while (true)
            {
                if (await Task.WhenAny(nextAction, nextCheck) == nextCheck)
                {
                    await nextCheck;
                    await ReopenLostPortsAsync(stoppingToken);
                    nextCheck = checkTimer.WaitForNextTickAsync(stoppingToken).AsTask();
                    continue;
                }

                if (!await nextAction)
                {
                    break;
                }
                while (portForwardChannel.Reader.TryRead(out PortForwardAction? action))
                {
                    await HandleActionAsync(action);
                }
                nextAction = portForwardChannel.Reader.WaitToReadAsync(stoppingToken).AsTask();
            }
        }
        catch (OperationCanceledException)
        {
            foreach (KeyValuePair<ushort, bool> pair in openedPorts)
            {
                await ClosePortAsync(pair.Key, CancellationToken.None);
            }
            openedPorts.Clear();
            throw;
        }

        async Task HandleActionAsync(PortForwardAction action)
        {
            switch (action)
            {
                case { Open: true, Port: var port } when !openedPorts.ContainsKey(port):
                    openedPorts[port] = await OpenPortAsync(port, stoppingToken);
                    break;
                case { Open: false, Port: var port } when openedPorts.ContainsKey(port):
                    await ClosePortAsync(port, stoppingToken);
                    openedPorts.TryRemove(port, out bool _);
                    lostPorts.Remove(port);
                    break;
            }
        }

        void ListenForOptionsChange()
        {
            IDisposable optionsMonitorDisposable = optionsProvider.OnChange(options =>
            {
                if (options.PortForward)
                {
                    // Remove ports opened prior. TODO: Delay closing port if player connections are still active?
                    foreach (KeyValuePair<ushort, bool> pair in openedPorts)
                    {
                        if (pair.Key == options.ServerPort)
                        {
                            continue;
                        }
                        portForwardChannel.Writer.TryWrite(new PortForwardAction(pair.Key, false));
                    }
                    // Open the new port.
                    portForwardChannel.Writer.TryWrite(new PortForwardAction(options.ServerPort, true));
                }
                else
                {
                    // Close all ports as port forwarding option is disabled.
                    foreach (KeyValuePair<ushort, bool> pair in openedPorts)
                    {
                        portForwardChannel.Writer.TryWrite(new PortForwardAction(pair.Key, false));
                    }
                }
            });
            stoppingToken.Register(() => optionsMonitorDisposable?.Dispose());
        }

        async Task QueueInitialPortOpenAsync()
        {
            if (optionsProvider.CurrentValue is { PortForward: true, ServerPort: var port })
            {
                await portForwardChannel.Writer.WriteAsync(new PortForwardAction(port, true), stoppingToken);
            }
        }
    }

    /// <summary>
    ///     Routers forget the ports opened through UPnP when they restart. The server can run for days: without this, players from other
    ///     networks couldn't join anymore until it's restarted too.
    /// </summary>
    private async Task ReopenLostPortsAsync(CancellationToken cancellationToken)
    {
        foreach (ushort port in openedPorts.Where(pair => pair.Value).Select(pair => pair.Key))
        {
            bool isOpen = await IsOpenAsync(port);
            bool wasReopened = false;
            if (!isOpen)
            {
                // Either the port or the router's UPnP address is gone
                NatHelper.ForgetDevices();
                isOpen = await IsOpenAsync(port);
                if (!isOpen)
                {
                    isOpen = wasReopened = await NatHelper.AddPortMappingAsync(port, Protocol.Udp, portMappingDescription, cancellationToken) == NatHelper.ResultCodes.SUCCESS;
                }
            }
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (isOpen)
            {
                if (lostPorts.Remove(port) || wasReopened)
                {
                    logger.ZLogInformation($"Server port {port:@Port} UDP wasn't open on your router anymore, it is again");
                }
            }
            else if (lostPorts.Add(port))
            {
                logger.ZLogWarning($"Server port {port:@Port} UDP isn't open on your router anymore: players from other networks can't join. Trying to open it again every {checkInterval.TotalMinutes:@Minutes} minutes");
            }
        }

        async Task<bool> IsOpenAsync(ushort port) => await NatHelper.GetPortMappingAsync(port, Protocol.Udp, cancellationToken) != null;
    }

    /// <returns>True if the router confirms that the port is open.</returns>
    private async Task<bool> OpenPortAsync(ushort port, CancellationToken cancellationToken = default)
    {
        if (await NatHelper.GetPortMappingAsync(port, Protocol.Udp, cancellationToken) != null)
        {
            logger.ZLogInformation($"Port {port:@Port} UDP is already port forwarded");
            return true;
        }

        NatHelper.ResultCodes mappingResult = await NatHelper.AddPortMappingAsync(port, Protocol.Udp, portMappingDescription, cancellationToken);
        if (!cancellationToken.IsCancellationRequested)
        {
            switch (mappingResult)
            {
                case NatHelper.ResultCodes.SUCCESS:
                    logger.ZLogInformation($"Server port {port:@Port} UDP has been automatically opened on your router (port is closed when server closes)");
                    break;
                case NatHelper.ResultCodes.CONFLICT_IN_MAPPING_ENTRY:
                    logger.ZLogWarning($"Port forward for {port:@Port} UDP failed. It appears to already be port forwarded or it conflicts with another port forward rule.");
                    break;
                case NatHelper.ResultCodes.UNKNOWN_ERROR:
                    logger.ZLogWarning($"Failed to port forward {port:@Port} UDP through UPnP. If using a VPN or you've manually port-forwarded, please disregard this warning. To disable this feature you can go into the server settings.");
                    break;
            }
        }
        return mappingResult == NatHelper.ResultCodes.SUCCESS && await NatHelper.GetPortMappingAsync(port, Protocol.Udp, cancellationToken) != null;
    }

    private async Task ClosePortAsync(ushort port, CancellationToken cancellationToken = default)
    {
        if (await NatHelper.DeletePortMappingAsync(port, Protocol.Udp, cancellationToken))
        {
            logger.ZLogInformation($"Removed port forward rule {port:@Port} UDP");
        }
        else
        {
            logger.ZLogInformation($"Failed to remove port forward rule {port:@Port} UDP");
        }
    }

    private record PortForwardAction(ushort Port, bool Open);
}
