# kp:// references

A `kp://` reference says where a value lives in a vault, never the value, so a file of references can be committed. `keypaste run` resolves each one when it starts a command.

## Forms

| Form | Names |
|---|---|
| `kp://<project>/<KEY>` | One variable of a project, in the stage the run chooses, such as `kp://acme-api/DATABASE_URL`. |
| `kp://<project>/<stage>/<KEY>` | One variable of one stage of a project, such as `kp://acme-api/staging/DATABASE_URL`. |
| `kp:///<group>/<title>#<field>` | One field of one item, by its group and title. Without `#<field>` it names the password. `?id=` and the item's UUID, 32 hex digits, before `#` finds the item by its UUID whatever its name is now, such as `kp:///work/Stripe?id=46C9B1FFBD4ABC4BBB260C6190BAD20C#STRIPE_KEY`. |

Every character other than letters, digits, `-`, `.`, `_` and `~` is percent-encoded, so a reference holds no space, quote or separator of its own, and a title holding `/` stays one segment.

## Variable IDs

A project's variable reference may end with `?id=` and the variable's ID, such as `kp://acme-api/staging/DATABASE_URL?id=r7bw2kna`, or `kp://acme-api/DATABASE_URL?id=r7bw2kna` without a stage. The ID is the one the project's record in the vault gives that variable ([What keypaste keeps in a KeePass file](kdbx.md#project-records)): 6 to 16 lowercase letters and digits, unique in the vault. An item reference takes the item's UUID instead, as above; its field stays after `#`.

- A reference with an ID resolves by the ID first: to the field the ID names now, in the stage the reference names or the run chooses, and only within the project the reference names, or the project that had that name before a rename while no other project uses the name. When the variable, or its project, has been renamed since, it still resolves, and `keypaste run` prints a warning naming the reference to write instead; the app's prompt and the run's list of what it injected name the variable released, such as `STRIPE_SECRET (file says STRIPE_KEY)`.
- An ID the vault does not know, such as one from another vault, resolves by the name the reference spells, with a warning offering the reference with the ID the vault gives that variable.
- An ID the vault knows whose variable cannot be reached is refused, never resolved by its name, since the name may now hold another value; the whole run starts nothing and names the cause:
  - the ID names a variable of another project;
  - the reference names a project's name from before a rename, which another project uses now;
  - the name the reference spells still names a variable, and the ID names another one;
  - its variable was removed, or its item deleted;
  - its item is no longer in the project;
  - its field is gone from its item and keypaste could not tell what it became, which the app shows on the project and `keypaste project show` lists;
  - more than one variable claims the ID, as a record edited by hand can.

  Rename the field back, or write the reference as the warning or `keypaste project export` gives it now.
- A reference without an ID resolves by its name, as it always has.
- The app's Copy reference writes a reference with its ID, giving the project and its variables IDs the first time.

## Reference fields

A field whose whole value is a reference gives the value of the field it names, under that field's type and rule, as one credential whose prompt and audit line name both fields. To a standard field, keypaste writes KeePass's own form, `{REF:<T|U|P|A|N>@I:<UUID>}`, which KeePassXC also resolves; to a custom field, it writes the item reference above with the item's UUID, which other KeePass apps show as text. A custom field's name that is not a variable name is percent-encoded after `#`, such as `#Secret%20key`. A reference may lead through others, up to 10 deep. One whose item or field is missing, that leads back to itself, or that searches by title or text rather than naming one item is refused, never given as its text.

## `.env.keypaste`

A folder's `.env.keypaste` links the folder to one project. It holds no value, so it can be committed, and it works whether git tracks it or ignores it.

```
[acme-api id=k3x9p2qa]
# keypaste-seal: 1 m4tq8vze 9c1e…b20d
```

- **The first line** names the project, `[<project> id=<project ID>]`. The name is there for people; the ID, from the project's record ([What keypaste keeps in a KeePass file](kdbx.md#project-records)), decides, so the file keeps working after the project is renamed.
- **The file loads the whole stage you choose** of that project: `dev`, unless `keypaste stage` chose another in that terminal or `keypaste run --stage` names one. The file names no stage. A run with no terminal attached and no app holding the vault open, such as a CI job, assumes no stage: it needs `--stage` or a stage `keypaste stage` chose.
- **Lines between** are optional. A stage-free reference, `KEY=kp://<project>/<KEY>` with or without `?id=`, adds a variable or gives one another name, and a literal, `LOG_LEVEL=debug`, adds a value as written; either takes the place of the stage's variable of the same name. A reference names the file's own project, or a name it had before a rename; one naming another project, a stage or a vault item is refused.
- **The last line is its seal,** `# keypaste-seal: 1 <key ID> <MAC>`, exactly once. It is a comment, so dotenv tools ignore it.

### The seal

The seal is HMAC-SHA256 under the project's seal key, which a protected field of the project's record holds, written as unpadded base64url. It covers the UTF-8 of `keypaste-env-seal`, `1`, the key ID and the project ID, each followed by a line feed, then every other line of the file, the first line included, each followed by a line feed. Before that the file is normalised: it must be valid UTF-8 within 1 MiB and hold no NUL; a leading byte order mark is dropped, CRLF and a lone CR become LF, and trailing blank lines are dropped; nothing else is trimmed. So a checkout that changes line endings keeps the seal, and any other change, a space included, breaks it.

Before the seal holds, keypaste reads only three things from the file, all covered by the seal: the format version, which must be `1`, the key ID, which must be the project's current key, and the project ID, which must name a project in an unlocked vault. Through the app, the ID finds its vault among the vaults the app has unlocked, and two holding it are refused, naming both; a run with no app checks it in the vault it opens, the vault in use or `--vault`. Nothing else in an unverified file chooses or loosens anything: no stage, vault or format comes from it. A second project line, a seal line anywhere but last, a line after the seal, a seal in another format, bytes that are not UTF-8 or a NUL are refused, never read some other way.

A teammate who holds the vault seals their own edit, so it loads on your computer without a question. A file whose seal fails or is missing is never used as it is: at the next `keypaste run` or shell hook load there, the app shows it against the copy last verified on this computer and offers Seal again, which seals it as it is, at your click, and counts every value in the clear the change adds. A comparison longer than the window shows whole, or with a line too long to show, offers no Seal again: read the file in an editor, then run `keypaste lock`, then `keypaste project use` in the folder, which prints the whole comparison and every literal with its value and seals only when you answer `y`.

### Which file a folder uses

`keypaste run` with no project and no `--env-file`, and the shell hook, use the nearest `.env.keypaste` at or above the folder they are in, stopping at the repository's root, the folder holding `.git`, or at your home folder. A subproject's file stands in for its repository's. The nearest file decides: one that fails its seal or cannot be read is refused, and keypaste never goes on to a file further up. A `.env.keypaste` that is a symbolic link is followed only to a file inside the folder holding the link; a link out of that folder, or to nothing, is refused. Only a regular file is read: keypaste opens the file without waiting, checks that it is a regular file, and reads it through that same open file, so a FIFO or a device by that name is refused rather than left waiting, and nothing put in its place in between is read.

On macOS and Linux a `.env.keypaste` another user owns is passed over as if it were not there, and the search goes on up. Outside your home folder, with no repository root on the way, the search reaches the filesystem's root, through folders such as `/tmp` that anyone can write to; this way a file someone else put there neither blocks your folder nor asks you anything. A file whose owner keypaste could not read is refused, never passed over. Windows reads no owner, so there the search goes up only to your home folder or a repository's root: in a folder under neither, only that folder's own file is used, and never one further up toward the drive's root.

A file without a project line, as keypaste wrote before 1.0.1, is not sealed, and `run`, the shell hook and the app refuse it: `keypaste project use <project>` in the folder shows you every line, then gives it its project line and seals it.

### Allow this folder

A sealed file says who wrote it, not where it is: copied into another folder, it still verifies. So the first time a run or the shell hook uses a folder on a computer, keypaste asks whether that folder uses that project: in the app, Allow this folder; in a terminal with no app, the same facts in a box and then `Allow this folder? [y/N]`, and without a terminal, nothing starts. The answer is kept on that computer, folder by folder, in a file under keypaste's home sealed with the vault's key, so a file edited, copied from another computer or put back from before a change counts as no answer at all. A folder moved, renamed or copied asks again. The Yes releases no value: each run and the hook still ask as their rules say.

### Writing one

```sh
keypaste project use acme-api
```

writes a sealed `.env.keypaste` in this folder, or seals the one here as it is after printing it against the copy last verified here and asking, and allows the folder on this computer ([keypaste project](cli/project.md#use)). The app writes the same file with Export .env.keypaste… and Move into keypaste, and `keypaste project export acme-api > .env.keypaste` prints it. The first seal makes the project's seal key, so it needs a keypaste that can save the vault.

### `--env-file`

`keypaste run --env-file <file>` runs any file you name, sealed or not: a sealed file's project and its lines through the vault opened in that terminal, or a file of references without a project line:

```
DATABASE_URL=kp://acme-api/staging/DATABASE_URL?id=r7bw2kna
```

- Every reference resolves, or nothing starts.
- A stage-free reference takes the stage `--stage` names. Without `--stage`, it takes the stage chosen in that terminal with `keypaste stage`, which needs keypaste's shell hook, and otherwise `dev`, but only in a terminal or with the vault open in the app: with neither, as in a CI job, nothing starts until `--stage` names one. A protected stage such as `prod` is still asked about in the app before anything is released, as when the file names it.
- A stage-named reference that lost its stage by mistake, such as `kp://acme-api/DATABASE_URL` written for `kp://acme-api/staging/DATABASE_URL`, is a valid stage-free reference: it resolves against the chosen stage rather than being refused. The line `keypaste run` prints names the stage it resolved.
- One file may hold both forms. A stage-named reference keeps its stage, unless `--stage` moves every reference to its stage.
- A line whose value is not a reference passes through as written. Those literal values are listed before the vault opens.

## Elsewhere

- An agent's `run` tool takes references in its `env` ([The bridge and its tools](mcp.md#running-a-command-with-secrets---allow-run)). A project's variable is named with its stage, since an agent has no terminal or folder to choose one from.
- `keypaste share` takes a reference in place of an item, and shares the field it names ([Share links](share-links.md)). A project's variable is named with its stage, so a link always shares the value you meant.

A file you name with `--env-file` is only as trustworthy as whoever wrote it: read it before you run with it. A folder's sealed file loads only once its seal holds and you allowed the folder ([THREATS](../THREATS.md) T-31, T-75, T-76).
