using System;
using System.IO.Pipes;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;

namespace MinecraftGuardian
{
    internal sealed class Caller
    {
        public string Sid { get; set; }
        public uint Session { get; set; }
        public bool ElevatedAdministrator { get; set; }
    }

    internal sealed class PipeServer : IDisposable
    {
        private readonly CancellationTokenSource stop = new CancellationTokenSource();
        private readonly Func<Caller, Request, Reply> handle;
        private readonly Action<string> log;
        private readonly Task[] workers;

        public PipeServer(Func<Caller, Request, Reply> handle, Action<string> log)
        {
            this.handle = handle;
            this.log = log;
            workers = new Task[4];
            for (int i = 0; i < workers.Length; i++) workers[i] = Accept();
        }

        private async Task Accept()
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    using (var pipe = WindowsPipe.Listen())
                    {
                        await pipe.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);
                        await Task.Run(() => Process(pipe)).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    if (stop.IsCancellationRequested) return;
                    log("Named pipe listener error: " + ex.GetType().Name);
                    await Task.Delay(1000).ConfigureAwait(false);
                }
            }
        }

        private void Process(NamedPipeServerStream pipe)
        {
            Request request;
            Caller caller = null;
            try
            {
                request = Json.Read<Request>(WindowsPipe.Read(pipe, WindowsPipe.MaxRequest));
                if (request == null || !WindowsPipe.GetNamedPipeClientSessionId(pipe.SafePipeHandle, out uint session) ||
                    session == 0) return;
                pipe.RunAsClient(() =>
                {
                    using (var identity = WindowsIdentity.GetCurrent(true))
                    {
                        if (identity?.User == null || identity.ImpersonationLevel != TokenImpersonationLevel.Impersonation)
                            return;
                        caller = new Caller
                        {
                            Session = session,
                            Sid = identity.User.Value,
                            ElevatedAdministrator = new WindowsPrincipal(identity).IsInRole(
                                WindowsBuiltInRole.Administrator)
                        };
                    }
                });
            }
            catch (Exception) { return; }
            if (caller == null || stop.IsCancellationRequested) return;
            Reply reply;
            try { reply = handle(caller, request); }
            catch (Exception ex) when (ex is InvalidOperationException || ex is ArgumentException ||
                ex is UnauthorizedAccessException)
            {
                reply = new Reply { Error = ex.Message };
            }
            catch (Exception ex)
            {
                log("Administrative operation failed: " + ex.GetType().Name);
                reply = new Reply { Error = "The Guardian service could not complete that operation." };
            }
            try { WindowsPipe.Write(pipe, Json.Write(reply), WindowsPipe.MaxReply); }
            catch (Exception) { }
        }

        public void Dispose()
        {
            stop.Cancel();
            if (Task.WaitAll(workers, 6000)) stop.Dispose();
        }
    }
}
