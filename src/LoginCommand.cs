using Spectre.Console.Cli;

namespace ClaudeFm;

sealed class LoginCommand : AsyncCommand
{
    /// <summary>Signs in to YouTube with the OAuth2 device-code flow and saves the token.</summary>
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
            using var http = YouTubeAuth.CreateHttpClient();
            var code = await YouTubeAuth.RequestDeviceCodeAsync(http, cancel.Token);

            Console.WriteLine($"Open {code.VerificationUrl} and enter the code:");
            Console.WriteLine();
            Console.WriteLine($"  {code.UserCode}");
            Console.WriteLine();
            Console.WriteLine("Consider using a spare Google account.");
            Console.WriteLine("Waiting for confirmation...");

            var token = await YouTubeAuth.PollForTokenAsync(http, code, cancel.Token);
            if (!AuthStore.Save(token))
            {
                await Console.Error.WriteLineAsync(
                    $"Signed in, but could not save credentials to {AuthStore.DefaultPath ?? "the config directory"}.",
                    CancellationToken.None
                );
                return 1;
            }

            Console.WriteLine($"Signed in. Saved credentials to {AuthStore.DefaultPath}.");
            return 0;
        }
        catch (OperationCanceledException)
        {
            await Console.Error.WriteLineAsync("Sign-in cancelled.", CancellationToken.None);
            return 1;
        }
        catch (YouTubeAuthException e)
        {
            await Console.Error.WriteLineAsync(e.Message, CancellationToken.None);
            return 1;
        }
        catch (Exception e)
        {
            await Console.Error.WriteLineAsync(
                $"Could not sign in: {e.Message}",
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
