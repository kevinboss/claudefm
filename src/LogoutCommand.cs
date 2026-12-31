using Spectre.Console.Cli;

namespace ClaudeFm;

sealed class LogoutCommand : AsyncCommand
{
    static readonly TimeSpan RevokeTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Revokes the saved YouTube OAuth token with Google and deletes the local credentials file.</summary>
    public override async Task<int> ExecuteAsync(
        CommandContext context,
        CancellationToken cancellationToken
    )
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        ConsoleCancelEventHandler onCancel = (_, e) =>
        {
            e.Cancel = true;
            cancel.Cancel();
        };
        Console.CancelKeyPress += onCancel;

        try
        {
            var token = AuthStore.Load();
            bool revoked = true;
            if (token != null)
            {
                using var http = YouTubeAuth.CreateHttpClient();
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel.Token);
                timeout.CancelAfter(RevokeTimeout);
                try
                {
                    revoked = await YouTubeAuth.RevokeTokenAsync(
                        http,
                        token.RefreshToken,
                        timeout.Token
                    );
                }
                catch (HttpRequestException)
                {
                    revoked = false;
                }
                catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
                {
                    revoked = false;
                }
            }

            if (!AuthStore.Delete())
            {
                Console.WriteLine("Not signed in.");
                return 0;
            }

            if (!revoked)
            {
                await Console.Error.WriteLineAsync(
                    "Removed local credentials, but could not revoke the token with Google. "
                        + "You can revoke access at https://myaccount.google.com/permissions.",
                    CancellationToken.None
                );
                return 0;
            }

            Console.WriteLine("Signed out.");
            return 0;
        }
        catch (OperationCanceledException)
        {
            await Console.Error.WriteLineAsync("Sign-out cancelled.", CancellationToken.None);
            return 1;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await Console.Error.WriteLineAsync(
                $"Could not remove the saved credentials: {e.Message}",
                CancellationToken.None
            );
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= onCancel;
        }
    }
}
