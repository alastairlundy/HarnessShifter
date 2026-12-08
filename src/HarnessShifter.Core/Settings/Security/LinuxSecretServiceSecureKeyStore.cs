namespace HarnessShifter.Core.Settings.Security;

/// <summary>
/// Linux implementation: Secret Service entries via the <c>secret-tool</c>
/// (libsecret) command line tool, carrying the provider name as a custom
/// <c>key</c> attribute.
/// </summary>
public sealed class LinuxSecretServiceSecureKeyStore : ISecureKeyStore
{
    private const string SecretTool = "secret-tool";

    private const string StoreOperation = "save to the Secret Service keyring";
    private const string LoadOperation = "load from the Secret Service keyring";
    private const string DeleteOperation = "delete from the Secret Service keyring";

    private const string SpawnFailure =
        "'secret-tool' was not found or could not be run; install the libsecret command line tools " +
        "(for example 'libsecret-tools') and ensure 'secret-tool' is on PATH";

    private const string NoSessionFailure =
        "no Secret Service keyring session is available; unlock or start a desktop keyring " +
        "(headless sessions need a Secret Service provider such as gnome-keyring or KWallet)";

    public LinuxSecretServiceSecureKeyStore()
    {
        if (!OperatingSystem.IsLinux())
        {
            throw SecureKeyStoreException.UnsupportedPlatform(
                "the Secret Service store only runs on Linux.");
        }
    }

    public async Task StoreAsync(string reference, string secret, CancellationToken cancellationToken = default)
    {
        string providerName = KeyReference.RequireProviderName(reference);

        // The secret goes on stdin, never on argv.
        using MemoryStream payload = new(Encoding.UTF8.GetBytes(secret));
        using StreamWriter writer = new(
            payload,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            leaveOpen: true);
        payload.Position = 0;

        BufferedProcessResult result = await SecureKeyStoreProcess.RunAsync(
            SecretTool,
            ["store", "--label", $"HarnessShifter {providerName}", "key", providerName],
            providerName,
            StoreOperation,
            SpawnFailure,
            writer,
            cancellationToken).ConfigureAwait(false);

        if (result.ExitCode != 0)
        {
            throw SecureKeyStoreException.OperationFailed(
                providerName, StoreOperation, NoSessionFailure + ".");
        }
    }

    public async Task<string> RetrieveAsync(string reference, CancellationToken cancellationToken = default)
    {
        string providerName = KeyReference.RequireProviderName(reference);

        BufferedProcessResult result = await SecureKeyStoreProcess.RunAsync(
            SecretTool,
            ["lookup", "key", providerName],
            providerName,
            LoadOperation,
            SpawnFailure,
            standardInput: null,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        // A miss and an unreachable keyring both exit non-zero and are
        // indistinguishable here; the keyring case surfaces with its own
        // instructive message the first time a key is stored (above). Either
        // way the store reports "no entry" - now by throwing.
        if (result.ExitCode != 0)
        {
            throw SecureKeyStoreException.AbsentKey(reference);
        }

        string password = result.StandardOutput.TrimEnd('\r', '\n');
        if (password.Length == 0)
        {
            // The entry exists but yielded no secret: the tool did not produce a
            // usable value, which is a store failure rather than an absence.
            throw SecureKeyStoreException.SecureOperationFailed(
                "Secret Service",
                "'secret-tool' returned an empty secret.");
        }

        return password;
    }

    public async Task DeleteAsync(string reference, CancellationToken cancellationToken = default)
    {
        string providerName = KeyReference.RequireProviderName(reference);

        // `secret-tool clear` succeeds when nothing matched, so a non-zero
        // exit is an operational failure (locked collection, unreachable
        // session) and is reported instead of swallowed.
        BufferedProcessResult result = await SecureKeyStoreProcess.RunAsync(
            SecretTool,
            ["clear", "key", providerName],
            providerName,
            DeleteOperation,
            SpawnFailure,
            standardInput: null,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (SecureKeyStoreProcess.LinuxDeleteFailed(result.ExitCode))
        {
            throw SecureKeyStoreException.OperationFailed(
                providerName, DeleteOperation, NoSessionFailure + ".");
        }
    }
}
