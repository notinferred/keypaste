using System.Buffers.Binary;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using KeePassLib;
using KeePassLib.Cryptography.KeyDerivation;
using KeePassLib.Keys;
using KeePassLib.Security;
using KeePassLib.Serialization;
using Keypaste.Core.HardwareKeys;
using Keypaste.Core.Internal;
using Keypaste.Core.Tests.HardwareKeys;
using Xunit;

namespace Keypaste.Core.Tests;

/// <summary>
/// An open vault's key is derived once and its saves reuse it, only for the key and settings a file opened with; a kept key that is
/// wrong, or not the one the new file's settings derive, never replaces the vault; and it goes with the vault that held it.
/// </summary>
/// <remarks>Alone, because derivations are counted in KeePassLib's one registry of key derivations, which every vault in the process derives through.</remarks>
[Collection(nameof(SavesTimedAlone))]
[Trait("Level", "Integration")]
[Trait("Needs", "Alone")]
public sealed class KeptKeyTests : IDisposable
{
    private const string _master = "correct horse battery staple";

    private static readonly VaultAccessChange _newPassword = new(true, AccessKeyfileChange.Keep);

    private static readonly KeyDerivationPolicy _stronger = new(new VaultKeyDerivation(KeyDerivationFunction.Argon2d, 2, CheapKeyDerivation.Memory, KdbxFormat.Argon2Parallelism));

    private static readonly byte[] _yubiKeySecret = Convert.FromHexString("00112233445566778899aabbccddeeff00112233");

    private readonly string _directory = Directory.CreateTempSubdirectory("keypaste-kept-key-").FullName;

    private readonly CountedDerivations _derivations = new();

    private string VaultPath => Path.Combine(_directory, "vault.kdbx");

    public void Dispose()
    {
        _derivations.Dispose();
        Directory.Delete(_directory, recursive: true);
    }

    [Fact]
    public void An_unlock_derives_once_and_no_save_after_it_derives()
    {
        Seed();
        var salt = Header(VaultPath)[11];
        Vault? vault = null;

        try
        {
            Assert.Equal(1, Derivations(() => vault = ClaimedVault.Open(VaultPath, _master)));
            Assert.Equal(0, Derivations(() => AddAndSave(vault!, "first")));
            Assert.Equal(0, Derivations(() => AddAndSave(vault!, "second")));
        }
        finally
        {
            vault?.Dispose();
        }

        Assert.Equal(salt, Header(VaultPath)[11]);
        Assert.Equal(["first", "second", "seed"], Titles(_master));
    }

    [Fact]
    public void A_new_vault_derives_for_its_first_save_and_again_to_read_it_back_then_no_more()
    {
        using var vault = ClaimedVault.Create(VaultPath, _master);

        Assert.Equal(2, Derivations(vault.Save));
        Assert.Equal(0, Derivations(() => AddAndSave(vault, "later")));
        Assert.Equal(["later"], Titles(_master));
    }

    [Fact]
    public void The_master_seed_the_encryption_IV_and_the_inner_stream_key_are_new_for_every_save()
    {
        Seed();
        using var vault = ClaimedVault.Open(VaultPath, _master);
        List<(string Seed, string Iv, string Inner)> saves = [];

        for (var save = 0; save < 3; save++)
        {
            vault.Save();
            var header = Header(VaultPath);
            saves.Add((Convert.ToHexString(header[4]), Convert.ToHexString(header[7]), Convert.ToHexString(InnerStreamKey(VaultPath))));
        }

        Assert.Equal(3, saves.Select(save => save.Seed).Distinct().Count());
        Assert.Equal(3, saves.Select(save => save.Iv).Distinct().Count());
        Assert.Equal(3, saves.Select(save => save.Inner).Distinct().Count());
    }

    [Fact]
    public void A_changed_password_derives_afresh_under_a_new_salt_and_reads_back_on_its_own()
    {
        Seed();
        var salt = Header(VaultPath)[11];

        using (var vault = ClaimedVault.Open(VaultPath, _master))
        {
            // The save, its read-back and the look at the file it left.
            Assert.Equal(3, Derivations(() => vault.ChangeAccess(_newPassword, "another password", "another password")));
            Assert.Null(KeptBy(vault));
        }

        Assert.NotEqual(salt, Header(VaultPath)[11]);
        Assert.Equal(["seed"], Titles("another password"));
        Assert.Throws<InvalidMasterPasswordException>(() => ClaimedVault.Open(VaultPath, _master));
    }

    [Fact]
    public void The_same_password_set_again_and_an_added_key_file_derive_afresh()
    {
        Seed();
        var keyfile = Path.Combine(_directory, "vault.key");
        File.WriteAllBytes(keyfile, RandomNumberGenerator.GetBytes(32));

        using (var vault = ClaimedVault.Open(VaultPath, _master))
        {
            Assert.Equal(3, Derivations(() => vault.ChangeAccess(_newPassword, _master, _master)));
        }

        using (var vault = ClaimedVault.Open(VaultPath, _master))
        {
            Assert.Equal(3, Derivations(() => vault.ChangeAccess(new VaultAccessChange(false, AccessKeyfileChange.Attach, keyfile), [], [])));
        }

        using (var vault = ClaimedVault.Open(VaultPath, _master, keyfile))
        {
            Assert.Equal(0, Derivations(() => AddAndSave(vault, "with a key file")));
        }

        Assert.Throws<InvalidMasterPasswordException>(() => ClaimedVault.Open(VaultPath, _master));
        using var reopened = ClaimedVault.Open(VaultPath, _master, keyfile);
        Assert.NotNull(reopened.Find("with a key file"));
    }

    [Fact]
    public void A_refused_access_change_goes_back_to_the_key_kept_for_the_old_password()
    {
        Seed();
        using var vault = ClaimedVault.Open(VaultPath, _master);
        vault.AfterSerializing = bytes => throw new VaultException("refused");
        Assert.Throws<VaultException>(() => vault.ChangeAccess(_newPassword, "another password", "another password"));
        vault.AfterSerializing = null;

        Assert.Equal(0, Derivations(() => AddAndSave(vault, "after")));
        Assert.Equal(["after", "seed"], Titles(_master));
    }

    [Fact]
    public void A_strengthened_vault_derives_afresh_and_then_keeps_the_stronger_key()
    {
        Seed();
        using var vault = ClaimedVault.Open(VaultPath, _master);
        Assert.True(vault.StrengthenKeyDerivation(_stronger));

        Assert.Equal(2, Derivations(vault.Save));
        Assert.Equal(0, Derivations(() => AddAndSave(vault, "after")));
        Assert.Equal(2UL, VaultKeyDerivation.Read(VaultPath)?.Iterations);
        Assert.Equal(["after", "seed"], Titles(_master));
    }

    [Fact]
    public void Strengthening_undone_before_it_was_saved_goes_back_to_the_kept_key()
    {
        Seed();
        using var vault = ClaimedVault.Open(VaultPath, _master);
        var before = vault.Checkpoint();
        Assert.True(vault.StrengthenKeyDerivation(KeyDerivationPolicy.Production));
        vault.Restore(before);

        Assert.Equal(0, Derivations(() => AddAndSave(vault, "after")));
        Assert.Equal(["after", "seed"], Titles(_master));
    }

    [Fact]
    public void A_vault_with_a_hardware_key_derives_and_asks_for_a_touch_at_every_save()
    {
        SoftwareYubiKey device = new(_yubiKeySecret);
        using HardwareKey key = new(device, 2);

        using (var created = ClaimedVault.CreateWith(VaultPath, _master, null, key))
        {
            AddAndSave(created, "seed");
            Assert.Null(KeptBy(created));
        }

        using var vault = ClaimedVault.Open(VaultPath, _master, null, key);
        Assert.Null(KeptBy(vault));

        foreach (var title in (string[])["first", "second"])
        {
            var salt = Header(VaultPath)[11];
            var asked = device.Challenges.Count;

            Assert.Equal(2, Derivations(() => AddAndSave(vault, title)));
            Assert.Equal(asked + 1, device.Challenges.Count);
            Assert.NotEqual(salt, Header(VaultPath)[11]);
        }

        Assert.Null(KeptBy(vault));
    }

    [Fact]
    public void Adding_a_hardware_key_and_removing_it_derive_afresh()
    {
        Seed();
        SoftwareYubiKey device = new(_yubiKeySecret);
        using HardwareKey key = new(device, 2);

        using (var vault = ClaimedVault.Open(VaultPath, _master))
        {
            Assert.Equal(3, Derivations(() => vault.ChangeAccess(new VaultAccessChange(false, AccessKeyfileChange.Keep) { HardwareKeyChange = AccessHardwareKeyChange.Attach, HardwareKey = key }, [], [])));
        }

        Assert.Throws<InvalidMasterPasswordException>(() => ClaimedVault.Open(VaultPath, _master));

        using (var vault = ClaimedVault.Open(VaultPath, _master, null, key))
        {
            Assert.Equal(3, Derivations(() => vault.ChangeAccess(new VaultAccessChange(false, AccessKeyfileChange.Keep) { HardwareKeyChange = AccessHardwareKeyChange.Remove }, [], [])));
        }

        Assert.Equal(["seed"], Titles(_master));
    }

    /// <summary>The file would open with the same wrong key it was made with, so its own read-back can't tell, and the person's password would not open it.</summary>
    [Fact]
    public void A_kept_key_that_is_no_longer_the_proven_one_is_refused_and_the_next_save_derives()
    {
        Seed();
        using var vault = ClaimedVault.Open(VaultPath, _master);
        var before = File.ReadAllBytes(VaultPath);
        vault.AddEntry(new VaultEntry { Title = "after", Password = "p" });
        Damage(KeptBy(vault)!);

        Assert.Throws<VaultException>(vault.Save);
        Assert.Equal(before, File.ReadAllBytes(VaultPath));

        Assert.Equal(2, Derivations(vault.Save));
        Assert.Equal(["after", "seed"], Titles(_master));
    }

    /// <summary>Bytes made whole under the kept key but naming a salt it does not come from, as a writer that redrew the salt and kept the key would make them.</summary>
    [Fact]
    public void Another_salt_in_the_new_files_header_than_the_kept_keys_is_refused()
    {
        Seed();
        using var vault = ClaimedVault.Open(VaultPath, _master);
        var before = File.ReadAllBytes(VaultPath);
        var kept = KeptBy(vault)!.Derived;
        vault.AddEntry(new VaultEntry { Title = "after", Password = "p" });
        vault.AfterSerializing = bytes => WithAnotherSalt(bytes, kept);

        Assert.Throws<VaultException>(vault.Save);
        Assert.Equal(before, File.ReadAllBytes(VaultPath));

        vault.AfterSerializing = null;
        vault.Save();
        Assert.Equal(["after", "seed"], Titles(_master));
    }

    /// <summary>One bit of the key, or of the salt it was derived under, goes wrong once it opened the file and before anything is recorded of it.</summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_key_or_salt_damaged_once_it_was_used_is_not_recorded_as_proven(bool key, bool atUnlock)
    {
        Seed();
        using var vault = atUnlock ? null : ClaimedVault.Open(VaultPath, _master);
        Assert.NotEqual(false, vault?.StrengthenKeyDerivation(_stronger));
        using DamageOnceUsed damage = new(_derivations, key, derivation: atUnlock ? 1 : 2);

        if (!atUnlock)
        {
            vault!.Save();
        }

        using var opened = atUnlock ? ClaimedVault.Open(VaultPath, _master) : null;
        damage.Dispose();
        Assert.True(damage.Done);
        var saving = vault ?? opened!;
        var before = File.ReadAllBytes(VaultPath);
        saving.AddEntry(new VaultEntry { Title = "after", Password = "p" });

        // Damage only the kept key's own copy can hold is refused; where the settings differ from the vault's own, the save derives.
        if (Record.Exception(saving.Save) is { } refused)
        {
            Assert.IsType<VaultException>(refused);
            Assert.Equal(before, File.ReadAllBytes(VaultPath));
            saving.Save();
        }

        Assert.Equal(["after", "seed"], Titles(_master));
    }

    [Fact]
    public void A_salt_shorter_than_KeePassLibs_is_replaced_at_the_next_save_whose_key_is_then_kept()
    {
        Seed();
        InFile(VaultPath, _master, database =>
        {
            database.KdfParameters.SetByteArray(Argon2Kdf.ParamSalt, RandomNumberGenerator.GetBytes(31));
            using var file = File.Create(VaultPath);
            new KdbxFile(database) { TransformedKey = database.MasterKey.GenerateKey32(database.KdfParameters) }.Save(file, null, KeePassLib.Serialization.KdbxFormat.Default, null);
        });
        Assert.Equal(31, SaltLength());
        using var vault = ClaimedVault.Open(VaultPath, _master);
        Assert.Null(KeptBy(vault));

        Assert.Equal(2, Derivations(() => AddAndSave(vault, "first")));
        Assert.Equal(32, SaltLength());
        Assert.Equal(0, Derivations(() => AddAndSave(vault, "second")));
        Assert.Equal(["first", "second", "seed"], Titles(_master));

        int SaltLength() => KdfParameters.DeserializeExt(Header(VaultPath)[11]).GetByteArray(Argon2Kdf.ParamSalt).Length;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Another_programs_new_salt_is_derived_for_once_and_saves_use_it(bool merge)
    {
        Seed();
        using var open = ClaimedVault.Open(VaultPath, _master);

        if (merge)
        {
            open.AddEntry(new VaultEntry { Title = "mine", Password = "p" });
        }

        SaveAsAnotherProgram(VaultPath);
        var theirs = Header(VaultPath)[11];
        Vault? copy = null;

        try
        {
            Assert.Equal(1, Derivations(() => copy = merge ? open.MergeAnotherSave().Copy : open.Reload()));
            var replaced = KeptBy(open)!;
            open.Dispose();
            Assert.Equal(0u, replaced.Derived.Length);

            Assert.Equal(0, Derivations(() => AddAndSave(copy!, "after")));
            Assert.Equal(theirs, Header(VaultPath)[11]);
        }
        finally
        {
            copy?.Dispose();
        }

        Assert.Equal(merge ? ["after", "mine", "seed"] : ["after", "seed"], Titles(_master));
    }

    [Fact]
    public void A_conflicted_copy_is_merged_under_the_vaults_own_salt_and_leaves_the_open_vaults_key()
    {
        Seed();
        var conflicted = Path.Combine(_directory, "vault (conflicted copy).kdbx");
        File.Copy(VaultPath, conflicted);

        using (var theirs = ClaimedVault.Open(conflicted, _master))
        {
            AddAndSave(theirs, "theirs");
        }

        SaveAsAnotherProgram(conflicted);
        var salt = Header(VaultPath)[11];
        using var open = ClaimedVault.Open(VaultPath, _master);
        var kept = KeptBy(open);

        // The copy and the vault's file, each opened with the password's own key.
        Assert.Equal(2, Derivations(() => Assert.Equal(VaultMergeSaveOutcome.Saved, open.MergeConflictedCopy(conflicted, save: true).Outcome)));
        Assert.Equal(salt, Header(VaultPath)[11]);
        Assert.Same(kept, KeptBy(open));
        Assert.Equal(32u, kept!.Derived.Length);
        Assert.Equal(["seed", "theirs"], Titles(_master));
    }

    [Fact]
    public void Closing_the_vault_zeroes_the_kept_key()
    {
        Seed();
        var vault = ClaimedVault.Open(VaultPath, _master);
        var kept = KeptBy(vault)!;
        Assert.Equal(32u, kept.Derived.Length);

        vault.Dispose();

        Assert.Null(KeptBy(vault));
        Assert.Empty(kept.Derived.ReadData());
        Assert.All((byte[])Field(kept, "_used")!, part => Assert.Equal(0, part));
    }

    [Fact]
    public void A_lock_just_before_a_save_reads_the_kept_key_says_the_vault_was_locked()
    {
        Seed();
        var before = File.ReadAllBytes(VaultPath);
        using var vault = ClaimedVault.Open(VaultPath, _master);
        _derivations.LookedUp = () =>
        {
            _derivations.LookedUp = null;
            Task.Run(vault.Dispose, TestContext.Current.CancellationToken).Wait(TestContext.Current.CancellationToken);
        };

        var failure = Assert.IsType<VaultNotSavedException>(Record.Exception(vault.Save));

        Assert.Equal("the vault was locked", failure.Why);
        Assert.Equal(before, File.ReadAllBytes(VaultPath));
    }

    [Fact]
    public void A_save_the_vault_is_closed_under_keeps_no_key_and_writes_nothing()
    {
        // With a key to keep, as a first save has, and with one kept.
        using (var created = ClaimedVault.Create(VaultPath, _master))
        {
            AssertClosedUnder(created);
            Assert.False(File.Exists(VaultPath));
        }

        Seed();
        var before = File.ReadAllBytes(VaultPath);
        using var opened = ClaimedVault.Open(VaultPath, _master);
        AssertClosedUnder(opened);
        Assert.Equal(before, File.ReadAllBytes(VaultPath));

        static void AssertClosedUnder(Vault vault)
        {
            vault.AfterSerializing = bytes =>
            {
                // Off this thread, as a lock closes a vault while its save runs.
                Task.Run(vault.Dispose, TestContext.Current.CancellationToken).Wait(TestContext.Current.CancellationToken);
                return bytes;
            };

            var failure = Record.Exception(vault.Save);

            Assert.IsType<ObjectDisposedException>(Assert.IsType<VaultNotSavedException>(failure).InnerException);
            Assert.Null(KeptBy(vault));
        }
    }

    [Fact]
    public void A_vault_opened_to_copy_from_keeps_no_key()
    {
        Seed();
        using var source = KeePassInterop.OpenReadOnly(VaultPath, Encoding.UTF8.GetBytes(_master), null);

        Assert.Null(KeptBy(source));
    }

    [Fact]
    public void Opening_with_the_parts_quick_unlock_keeps_derives_again()
    {
        Seed();
        VaultKeyParts parts;

        using (var vault = ClaimedVault.Open(VaultPath, _master))
        {
            parts = vault.ExportKeyParts();
        }

        using (parts)
        {
            Vault? again = null;
            Assert.Equal(1, Derivations(() => again = ClaimedVault.Open(VaultPath, parts, null)));

            using (again)
            {
                Assert.Equal(0, Derivations(() => AddAndSave(again!, "after")));
            }
        }

        Assert.Equal(["after", "seed"], Titles(_master));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_AES_KDF_vault_and_a_KDBX_3_1_one_save_as_KDBX_4_with_the_key_they_opened_with(bool old)
    {
        if (old)
        {
            Seed();
            Kdbx31.SaveAs(VaultPath, _master);
            Assert.Equal(3, KdbxHeader.Read(VaultPath).FormatMajorVersion);
        }
        else
        {
            KdbxImportTests.WriteForeign(VaultPath, _master, "AES-KDF");
        }

        Vault? vault = null;
        Assert.Equal(1, Derivations(() => vault = ClaimedVault.Open(VaultPath, _master)));

        using (vault)
        {
            Assert.Equal(0, Derivations(() => AddAndSave(vault!, "after")));
        }

        Assert.Equal(4, KdbxHeader.Read(VaultPath).FormatMajorVersion);
        Assert.Equal((KeyDerivationFunction.AesKdf, 1000UL), (VaultKeyDerivation.Read(VaultPath)!.Function, VaultKeyDerivation.Read(VaultPath)!.Iterations));
        Assert.Contains("after", Titles(_master));
    }

    private void Seed()
    {
        using var vault = ClaimedVault.Create(VaultPath, _master);
        AddAndSave(vault, "seed");
    }

    private static void AddAndSave(Vault vault, string title)
    {
        vault.AddEntry(new VaultEntry { Title = title, Password = "p" });
        vault.Save();
    }

    private int Derivations(Action act)
    {
        var before = _derivations.Count;
        act();
        return _derivations.Count - before;
    }

    /// <summary>The titles in the vault's file, opened by KeePassLib alone with the person's password, as another program opens it.</summary>
    private string[] Titles(string password)
    {
        string[] titles = [];
        InFile(VaultPath, password, database => titles = [.. database.RootGroup.GetEntries(true).Select(entry => entry.Strings.ReadSafe(PwDefs.TitleField)).Order(StringComparer.Ordinal)]);
        return titles;
    }

    /// <summary>The vault saved as another program saves it, under a salt of its own.</summary>
    private static void SaveAsAnotherProgram(string path) => InFile(path, _master, database => database.Save(null));

    private static void InFile(string path, string password, Action<PwDatabase> act)
    {
        CompositeKey key = new();
        key.AddUserKey(new KcpPassword(Encoding.UTF8.GetBytes(password), false));
        PwDatabase database = new();

        try
        {
            database.Open(IOConnectionInfo.FromPath(path), key, null);
            act(database);
        }
        finally
        {
            database.Close();
        }
    }

    private static byte[] WithAnotherSalt(byte[] bytes, ProtectedBinary kept)
    {
        CompositeKey key = new();
        key.AddUserKey(new KcpPassword(Encoding.UTF8.GetBytes(_master), false));
        PwDatabase database = new() { MasterKey = key };

        try
        {
            new KdbxFile(database).Load(new MemoryStream(bytes), KeePassLib.Serialization.KdbxFormat.Default, null);
            database.KdfParameters.SetByteArray(Argon2Kdf.ParamSalt, RandomNumberGenerator.GetBytes(32));
            MemoryStream made = new();
            new KdbxFile(database) { TransformedKey = kept }.Save(made, null, KeePassLib.Serialization.KdbxFormat.Default, null);
            return made.ToArray();
        }
        finally
        {
            database.Close();
        }
    }

    private static ProvenKey? KeptBy(Vault vault) => KeptBy((KeePassInterop)Field(vault, "_interop")!);

    private static ProvenKey? KeptBy(KeePassInterop vault) => (ProvenKey?)Field(vault, "_proven");

    private static void Damage(ProvenKey kept) => ((byte[])Field(kept.Derived, "m_pbData")!)[0] ^= 1;

    private static object? Field(object of, string name) =>
        of.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(of);

    /// <summary>A KDBX 4 file's outer header fields by their number: 4 is the master seed, 7 the encryption IV and 11 the key derivation's settings.</summary>
    private static Dictionary<int, byte[]> Header(string path) => Header(File.ReadAllBytes(path), out _);

    internal static Dictionary<int, byte[]> Header(byte[] file, out int length)
    {
        Dictionary<int, byte[]> fields = [];
        length = 12;

        for (var id = -1; id != 0;)
        {
            id = file[length];
            var size = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(length + 1));
            fields[id] = file.AsSpan(length + 5, size).ToArray();
            length += 5 + size;
        }

        return fields;
    }

    /// <summary>The key of the inner stream, which follows the blocks' decryption, read as another program reads it.</summary>
    private static byte[] InnerStreamKey(string path)
    {
        var file = File.ReadAllBytes(path);
        var header = Header(file, out var at);
        var settings = KdfParameters.DeserializeExt(header[11]);
        var composite = SHA256.HashData(SHA256.HashData(Encoding.UTF8.GetBytes(_master)));
        var derived = KdfPool.Get(settings.KdfUuid).Transform(composite, settings);
        using MemoryStream encrypted = new();

        // Past the header's hash and its HMAC, each block is its HMAC, its size and its bytes, until one of no bytes.
        for (at += 64; ;)
        {
            var size = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(at + 32));

            if (size == 0)
            {
                break;
            }

            encrypted.Write(file, at + 36, size);
            at += 36 + size;
        }

        using var aes = Aes.Create();
        aes.Key = SHA256.HashData([.. header[4], .. derived]);
        using MemoryStream compressed = new(aes.DecryptCbc(encrypted.ToArray(), header[7]));
        using GZipStream plain = new(compressed, CompressionMode.Decompress);
        using BinaryReader inner = new(plain);

        while (true)
        {
            var id = inner.ReadByte();
            var field = inner.ReadBytes(inner.ReadInt32());

            if (id == 2)
            {
                return field;
            }
        }
    }

    /// <summary>Flips one bit of the key a given derivation gave, in KeePassLib's own copy right after its first read, or of the salt right after the derivation.</summary>
    /// <remarks>It sees KeePassLib's copies through the hook its plugins protect them in memory with, so nothing of keypaste or KeePassLib changes for it.</remarks>
    private sealed class DamageOnceUsed : IDisposable
    {
        private readonly CountedDerivations _derivations;
        private byte[]? _key;
        private int _protected;

        internal DamageOnceUsed(CountedDerivations derivations, bool key, int derivation)
        {
            _derivations = derivations;
            derivations.Derived = (derived, settings) =>
            {
                if (--derivation != 0)
                {
                    return;
                }

                if (key)
                {
                    _key = [.. derived];
                    return;
                }

                var salt = settings.GetByteArray(Argon2Kdf.ParamSalt);
                salt[0] ^= 1;
                settings.SetByteArray(Argon2Kdf.ParamSalt, salt);
                Done = true;
            };
            ProtectedBinary.ExtCrypt = (data, direction, _) =>
            {
                // Protected when it is made, and again after each read.
                if (direction == PbCryptFlags.Encrypt && _key is not null && data.AsSpan().SequenceEqual(_key) && ++_protected == 2)
                {
                    data[0] ^= 1;
                    Done = true;
                }
            };
        }

        internal bool Done { get; private set; }

        public void Dispose()
        {
            ProtectedBinary.ExtCrypt = null;
            _derivations.Derived = null;
        }
    }
}
