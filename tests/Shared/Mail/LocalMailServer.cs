using System.Reflection;
using DeskNotifier.Plugins.Mail.Imap;

namespace DeskNotifier.Plugins.Mail.Tests;

/// <summary>真的 IMAP 程式，但是不管設定寫哪個主機都連到本機。Gmail 的主機寫死在插件裡，測試不能真的連出去。</summary>
internal class LocalMailServer : DispatchProxy
{
    private ImapMailServer _server = null!;

    public static IMailServer Connect(int port)
    {
        var proxy = Create<IMailServer, LocalMailServer>();
        ((LocalMailServer)(object)proxy)._server = new ImapMailServer(port, (_, _, _, _) => true);
        return proxy;
    }

    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name == nameof(IMailServer.SignInAsync)) args![0] = "127.0.0.1";
        return method.Invoke(_server, BindingFlags.DoNotWrapExceptions, null, args, null);
    }
}
