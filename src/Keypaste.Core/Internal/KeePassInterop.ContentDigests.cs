extern alias KeePass;

using KeePass::KeePassLib;
using KeePass::KeePassLib.Collections;
using KeePass::KeePassLib.Security;

namespace Keypaste.Core.Internal;

internal sealed partial class KeePassInterop
{
    /// <summary>Keyed digests of entries' and groups' content, equal where KeePassLib's merge finds the content equal.</summary>
    /// <remarks>
    /// An entry is compared as <c>EqualsEntry</c> compares it with <c>IgnoreParentGroup</c>, <c>IgnoreLastAccess</c>, <c>IgnoreHistory</c>
    /// and <c>NullEmptyEquivStd</c>, times in whole seconds, and a group by what <c>AssignProperties</c> copies but its access times. Each
    /// attachment enters as its SHA-256, taken once per instance. Custom data's own times, which KeePassLib keeps internal, the stamp KeePassXC rewrites on every save, keypaste's save count, which a merge sets itself, a merge's mark on a version it kept, an entry's kept kind, which a save writes without a new time, its links to projects, and its hidden notes, the last three resolved by a merge's own rules, are left out.
    /// </remarks>
    private sealed class ContentDigests(byte[] key) : IDisposable
    {
        private readonly IncrementalHash _hmac = IncrementalHash.CreateHMAC(HashAlgorithmName.SHA256, key);
        private readonly Dictionary<ProtectedBinary, byte[]> _attachments = new(ReferenceEqualityComparer.Instance);

        // Hands the hash one run of bytes for an entry's many small parts, as each hand-over costs more than hashing them. It holds values, so it is cleared as each digest ends.
        private readonly byte[] _run = GC.AllocateUninitializedArray<byte>(4096, pinned: true);
        private int _held;

        /// <summary>How many runs the hash was handed.</summary>
        internal int HandOvers { get; private set; }

        internal byte[] Of(PwEntry entry) => Digest(entry, customData: true);

        /// <summary>An entry's digest and the one <see cref="OfHistoryCopy"/> gives it, from one reading of its content.</summary>
        internal (byte[] Whole, byte[] HistoryCopy) OfBoth(PwEntry entry)
        {
            AddContent(entry);
            HandOver();
            var historyCopy = _hmac.GetCurrentHash();
            Add(entry.CustomData);
            return (End(), historyCopy);
        }

        /// <summary>An entry's digest with what a merge settles by its own rules too: which custom fields are protected, its kind, its links to projects and its hidden notes.</summary>
        internal byte[] OfWhole(PwEntry entry)
        {
            Append("whole"u8);
            Add(string.Join('\n', entry.Strings.Where(field => field.Value.IsProtected && !PwDefs.IsStandardField(field.Key)).Select(field => field.Key).Order(StringComparer.Ordinal)));

            foreach (string name in (string[])[ItemKinds.CustomDataKey, ItemIdentity.CustomDataKey, _hiddenNotes])
            {
                Add(entry.CustomData.Get(name) ?? string.Empty);
            }

            // Ends the digest begun above.
            return Digest(entry, customData: true);
        }

        /// <summary>An entry's digest without its custom data, which KeePassXC leaves out of the versions it keeps in history.</summary>
        internal byte[] OfHistoryCopy(PwEntry entry) => Digest(entry, customData: false);

        private byte[] Digest(PwEntry entry, bool customData)
        {
            AddContent(entry);

            if (customData)
            {
                Add(entry.CustomData);
            }

            return End();
        }

        private void AddContent(PwEntry entry)
        {
            Append("entry"u8);
            Add(entry.Uuid);

            List<KeyValuePair<string, ProtectedString>> fields =
            [
                // KeePassLib keeps the names in ordinal order, as it does those of attachments and custom data.
                .. entry.Strings.Where(field => !(field.Value.IsEmpty && PwDefs.IsStandardField(field.Key))),
            ];
            Add(fields.Count);

            foreach ((string name, ProtectedString value) in fields)
            {
                Add(name);
                byte[] utf8 = value.ReadUtf8();

                try
                {
                    Add(utf8);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(utf8);
                }
            }

            Add((long)entry.Binaries.UCount);

            if (entry.Binaries.UCount > 0)
            {
                foreach ((string name, ProtectedBinary content) in entry.Binaries)
                {
                    Add(name);
                    Add(content.IsProtected);
                    Append(DigestOf(content));
                }
            }

            Add(entry.AutoType.Enabled);
            Add((long)entry.AutoType.ObfuscationOptions);
            Add(entry.AutoType.DefaultSequence);
            Add(entry.AutoType.AssociationsCount);

            foreach (AutoTypeAssociation association in entry.AutoType.Associations)
            {
                Add(association.WindowName);
                Add(association.Sequence);
            }

            Add((long)entry.IconId);
            Add(entry.CustomIconUuid);
            Add(entry.ForegroundColor.IsEmpty);
            Add(entry.ForegroundColor.ToArgb());
            Add(entry.BackgroundColor.IsEmpty);
            Add(entry.BackgroundColor.ToArgb());
            Add(Second(entry.CreationTime));
            Add(Second(entry.LastModificationTime));
            Add(Second(entry.ExpiryTime));
            Add(entry.Expires);
            Add(entry.OverrideUrl);
            Add(entry.QualityCheck);

            lock (_tagsGate)
            {
                Add(entry.Tags);
            }
        }

        internal byte[] Of(PwGroup group) => Digest(group, stamps: true);

        /// <summary>A group's digest without what an edit of an entry in it, or only viewing it, changes.</summary>
        internal byte[] OfDetails(PwGroup group) => Digest(group, stamps: false);

        private byte[] Digest(PwGroup group, bool stamps)
        {
            Append("group"u8);
            Add(group.Uuid);
            Add(group.Name);
            Add(group.Notes);
            Add((long)group.IconId);
            Add(group.CustomIconUuid);
            Add(Second(group.CreationTime));
            Add(stamps ? Second(group.LastModificationTime) : 0);
            Add(Second(group.ExpiryTime));
            Add(group.Expires);
            Add(group.DefaultAutoTypeSequence);
            Add(group.EnableAutoType);
            Add(group.EnableSearching);
            Add(stamps ? group.LastTopVisibleEntry : PwUuid.Zero);
            Add(TagsOf(group));
            Add(group.CustomData);
            return End();
        }

        /// <summary>A text's digest.</summary>
        internal byte[] Of(string text)
        {
            Append("text"u8);
            Add(text);
            return End();
        }

        public void Dispose()
        {
            CryptographicOperations.ZeroMemory(_run);
            _hmac.Dispose();
        }

        private byte[] End()
        {
            HandOver();
            return _hmac.GetHashAndReset();
        }

        private void HandOver()
        {
            var run = _run.AsSpan(0, _held);
            _hmac.AppendData(run);
            HandOvers++;
            CryptographicOperations.ZeroMemory(run);
            _held = 0;
        }

        private void Append(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length > _run.Length - _held)
            {
                HandOver();
            }

            if (bytes.Length > _run.Length)
            {
                _hmac.AppendData(bytes);
                HandOvers++;
                return;
            }

            bytes.CopyTo(_run.AsSpan(_held));
            _held += bytes.Length;
        }

        private byte[] DigestOf(ProtectedBinary content)
        {
            if (!_attachments.TryGetValue(content, out byte[]? digest))
            {
                byte[] bytes = content.ReadData();

                try
                {
                    digest = SHA256.HashData(bytes);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(bytes);
                }

                _attachments[content] = digest;
            }

            return digest;
        }

        private void Add(ReadOnlySpan<byte> bytes)
        {
            Add((long)bytes.Length);
            Append(bytes);
        }

        private void Add(string text)
        {
            var length = Encoding.UTF8.GetByteCount(text);

            if (length > _run.Length)
            {
                Add(Encoding.UTF8.GetBytes(text));
                return;
            }

            Add((long)length);

            if (length > _run.Length - _held)
            {
                HandOver();
            }

            _held += Encoding.UTF8.GetBytes(text, _run.AsSpan(_held));
        }

        private void Add(long number)
        {
            Span<byte> bytes = stackalloc byte[sizeof(long)];
            BinaryPrimitives.WriteInt64LittleEndian(bytes, number);
            Append(bytes);
        }

        private void Add(bool flag) => Add(flag ? 1L : 0L);

        private void Add(bool? flag) => Add(flag switch { null => 2L, true => 1L, false => 0L });

        private void Add(PwUuid id) => Append(id.UuidBytes);

        private void Add(List<string> tags)
        {
            Add((long)tags.Count);

            foreach (string tag in tags)
            {
                Add(tag);
            }
        }

        private void Add(StringDictionaryEx data)
        {
            List<KeyValuePair<string, string>> items =
            [
                .. data.Where(item => item.Key is not (PwEntry.KeptVersionKey or PwEntry.LegacyKeptVersionKey or _keePassXcStamp or _saveCountKey or ItemKinds.CustomDataKey or ItemIdentity.CustomDataKey or _hiddenNotes)),
            ];
            Add((long)items.Count);

            foreach ((string name, string value) in items)
            {
                Add(name);
                Add(value);
            }
        }
    }
}
