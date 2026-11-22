using Junevy.Communication.Ftp.DependencyInjection;
using Junevy.Communication.Ftp.Tests.TestSupport;
using Junevy.Communication.Testing;

namespace Junevy.Communication.Ftp.Tests;

/// <summary>
/// 释放的规则（P6-C8）：<c>ConnectAsync</c> 与 <c>DisconnectAsync</c> 在释放之后抛 <see cref="ObjectDisposedException"/>；
/// <c>Dispose</c> 与 <c>DisposeAsync</c> 可以重复调用。
/// </summary>
[Collection(SocketTimingCollection.Name)]
public sealed class FtpDisposeTests
{
    // 释放最多等一次 QUIT 的读超时（2 秒）；留足余量，只用来区分"完成"与"死锁"。
    private const int UiLimitMs = 10000;

    [Fact]
    public async Task Dispose_CanBeCalledRepeatedly_InAnyOrder()
    {
        await using FakeFtpServer server = FakeFtpServer.Start();
        var client = FtpClient.Create(FtpTestClients.OptionsFor(server));

        client.Dispose();
        client.Dispose();
        await client.DisposeAsync();
        await client.DisposeAsync();

        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task ConnectAfterDispose_ThrowsObjectDisposedException()
    {
        await using FakeFtpServer server = FakeFtpServer.Start();
        var client = FtpClient.Create(FtpTestClients.OptionsFor(server));
        await client.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.ConnectAsync());
        Assert.Equal(0, server.ConnectionCount);
    }

    [Fact]
    public async Task DisconnectAfterDispose_ThrowsObjectDisposedException()
    {
        await using FakeFtpServer server = FakeFtpServer.Start();
        var client = FtpClient.Create(FtpTestClients.OptionsFor(server));
        await client.DisposeAsync();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.DisconnectAsync());
    }

    [Fact]
    public async Task DisposeWhileConnected_SendsQuit_BestEffort()
    {
        await using FakeFtpServer server = FakeFtpServer.Start();
        var client = FtpClient.Create(FtpTestClients.OptionsFor(server));
        await client.ConnectAsync();

        await client.DisposeAsync();

        Assert.Contains(server.Commands.Snapshot(), c => c.Verb == "QUIT");
        Assert.False(client.IsConnected);
    }

    // 界面线程上的同步释放（2026-11-23 消费方报告的死锁）：FluentFTP 内部的 await 不带 ConfigureAwait(false)，
    // 在界面线程上开始的 SDK 调用会把后续步骤投递回界面线程，而同步的 Dispose 正阻塞着它。
    [Fact]
    public async Task Dispose_OnUiThread_WhileConnected_DoesNotDeadlock()
    {
        await using FakeFtpServer server = FakeFtpServer.Start();
        using var ui = new UiThreadContext();
        var client = FtpClient.Create(FtpTestClients.OptionsFor(server));
        await Arrival.WithinAsync(ui.RunAsync(async () => Assert.True((await client.ConnectAsync()).IsSuccess)), UiLimitMs);

        await Arrival.WithinAsync(ui.RunAsync(client.Dispose), UiLimitMs);

        Assert.Contains(server.Commands.Snapshot(), c => c.Verb == "QUIT");
        Assert.False(client.IsConnected);
    }

    // 工厂（以及 DI 容器）的同步释放经 NamedRegistry 同步等待每个客户端的 DisposeAsync，同样不能依赖界面线程。
    [Fact]
    public async Task FactoryDispose_OnUiThread_WhileConnected_DoesNotDeadlock()
    {
        await using FakeFtpServer server = FakeFtpServer.Start();
        using var ui = new UiThreadContext();
        var factory = new FtpClientFactory();
        FtpClient client = factory.GetOrAdd("line1", FtpTestClients.OptionsFor(server));
        await Arrival.WithinAsync(ui.RunAsync(async () => Assert.True((await client.ConnectAsync()).IsSuccess)), UiLimitMs);

        await Arrival.WithinAsync(ui.RunAsync(factory.Dispose), UiLimitMs);

        Assert.Contains(server.Commands.Snapshot(), c => c.Verb == "QUIT");
        Assert.False(client.IsConnected);
    }
}
