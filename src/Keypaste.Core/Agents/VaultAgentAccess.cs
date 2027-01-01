using Keypaste.Core.Projects;

namespace Keypaste.Core.Agents;

/// <summary>Reads the facts an agent's access depends on from the open vault.</summary>
public static class VaultAgentAccess
{
    extension(AccessMap)
    {
        internal static AccessMap Read(Vault vault, Home.VaultIdentity identity) => AccessMap.Read(vault, identity.Key, identity.Path);

        internal static AccessMap Read(Vault vault, string key, string path, string? only = null)
        {
            var (root, items, folders, memberships) = vault.ReadAccessPlaces(only);
            return new AccessMap(new KnownVault(vault.NewAccessId, key, root, path), memberships, items, folders);
        }
    }

    extension(LinkedAccess)
    {
        /// <summary>Reads what sentences mean in the open vault, which writes nothing.</summary>
        /// <param name="vault">The open vault.</param>
        /// <param name="identity">The vault as every keypaste process names it, by its path.</param>
        /// <param name="sentences">The sentences.</param>
        /// <returns>What decides requests until the vault or the sentences change.</returns>
        /// <exception cref="ArgumentException">A sentence's place has parts that don't go together.</exception>
        public static LinkedAccess Read(Vault vault, Home.VaultIdentity identity, AccessSentences sentences)
        {
            ArgumentNullException.ThrowIfNull(vault);
            ArgumentNullException.ThrowIfNull(identity);
            ArgumentNullException.ThrowIfNull(sentences);
            return AccessMap.Read(vault, identity).Follow(sentences);
        }

        /// <summary>Reads what sentences mean for one item, as <see cref="Read(Vault, Home.VaultIdentity, AccessSentences)"/> does, without reading any other: it answers for no other item.</summary>
        /// <param name="vault">The open vault.</param>
        /// <param name="identity">The vault as every keypaste process names it, by its path.</param>
        /// <param name="sentences">The sentences.</param>
        /// <param name="item">The item's UUID as hex.</param>
        /// <returns>What a screen says of that item; never what decides a request.</returns>
        public static LinkedAccess ReadFor(Vault vault, Home.VaultIdentity identity, AccessSentences sentences, string item)
        {
            ArgumentNullException.ThrowIfNull(vault);
            ArgumentNullException.ThrowIfNull(identity);
            ArgumentNullException.ThrowIfNull(sentences);
            ArgumentNullException.ThrowIfNull(item);
            return AccessMap.Read(vault, identity.Key, identity.Path, item).Follow(sentences);
        }

        /// <summary>Reads what sentences mean in the open vault, named by its path's <see cref="Home.VaultIdentity.Key"/>.</summary>
        internal static LinkedAccess ReadAt(Vault vault, string key, AccessSentences sentences) => AccessMap.Read(vault, key, vault.Path).Follow(sentences);
    }

    extension(VaultContents)
    {
        /// <summary>Reads them.</summary>
        /// <param name="vault">The open vault.</param>
        /// <returns>What it holds.</returns>
        public static VaultContents Read(Vault vault)
        {
            ArgumentNullException.ThrowIfNull(vault);
            var (_, items, folders, memberships) = vault.ReadAccessPlaces();
            var places = AccessMap.PlacesOf(memberships);
            return new VaultContents(
                places,
                [.. folders.Select(folder => new ContentFolder(folder.Key, folder.Value.Name, folder.Value.Within)).OrderBy(folder => folder.Name, StringComparer.CurrentCultureIgnoreCase)],
                [
                    .. items.Where(item => item.Name is { } name && !ReservedGroups.IsReserved(name.GroupPath))
                        .OrderBy(item => item.Name!.Title, StringComparer.CurrentCultureIgnoreCase)
                        .Select(item => new ContentItem(item.Id, item.Name!, item.Kind, item.Folders)
                        {
                            Projects = [.. places.Where(place => place.Tags.Any(tag => item.Tags.Contains(tag, StringComparer.Ordinal))).Select(place => place.ProjectId).Distinct(StringComparer.Ordinal)],
                        }),
                ],
                (from item in items
                 where item.Name is not null
                 from subject in item.Subjects
                 where !subject.IsAttachment && vault.ShowsAsNotSecret(item.Name!, subject.Name)
                 from project in item.Tags.SelectMany(tag => ProjectTag.ProjectsOf([tag])).Distinct(StringComparer.Ordinal)
                 select (project, subject.Name)).Distinct().Count());
        }
    }

    extension(AgentGain)
    {
        /// <summary>Whether taking an item out of environments lets an agent do more with it.</summary>
        /// <param name="access">What is set for the open vault.</param>
        /// <param name="vault">The open vault.</param>
        /// <param name="leaving">The item and the tags it loses.</param>
        /// <param name="now">The time.</param>
        /// <returns>Whether any of its values is then less strictly given.</returns>
        public static bool IsByLeaving(LinkedAccess access, Vault vault, ProjectTagged leaving, DateTimeOffset now)
        {
            ArgumentNullException.ThrowIfNull(access);
            ArgumentNullException.ThrowIfNull(vault);
            ArgumentNullException.ThrowIfNull(leaving);

            if (vault.EntryUuid(leaving.Entry) is not { } item)
            {
                return false;
            }

            HashSet<KeyStage> left = [.. leaving.Tags.Select(ProjectTag.Read).Where(tag => tag.Kind == ProjectTagKind.Member).Select(tag => new KeyStage(tag.Project!, tag.Environment!))];
            var kind = vault.Find(leaving.Entry)?.Kind ?? default;
            List<(RequestSubject Subject, RuledType Kind)> values =
            [
                .. CredentialFields.All.Append(CredentialFields.Totp).Select(name => (RequestSubject.OfField(name), new RuledType(FieldTypes.OfRequest(name, kind, null, false)))),
                (RequestSubject.OfField(CredentialFields.Totp), new RuledType(FieldType.OneTimeCode, SetupKey: true)),
                .. access.AttachmentsOf(item).Select(attachment => (attachment, new RuledType(FieldType.File))),
                .. (vault.Fields(leaving.Entry) ?? []).Select(field => (RequestSubject.OfField(field.Name), new RuledType(FieldTypes.OfCustom(field.Name, kind, field.Type, field.IsProtected)))),
            ];

            return AgentGain.IsByLeaving(access, item, left, values, now);
        }
    }
}
