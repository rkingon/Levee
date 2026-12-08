using Levee;

namespace Examples.Application;

// begin-snippet: held-socket-port
// Acme's chat pushes a tenant's messages over a socket its account holds open: the app's own port over Levee's, marked to run
// long, so its adapter runs as a long step, outside any transaction.
[Port(RunsLong = true)]
public interface IAcmeChatSocket : IInboundSocket;
// end-snippet
