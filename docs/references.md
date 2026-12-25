# kp:// references

A `kp://` reference says where a value lives in a vault, never the value, so a reference can be written down and shared. keypaste resolves it when an AI tool's run or a share link uses it.

## Forms

| Form | Names |
|---|---|
| `kp://<project>/<KEY>` | One variable of a project, in the stage the run chooses, such as `kp://acme-api/DATABASE_URL`. |
| `kp://<project>/<stage>/<KEY>` | One variable of one stage of a project, such as `kp://acme-api/staging/DATABASE_URL`. |
| `kp:///<group>/<title>#<field>` | One field of one item, by its group and title. Without `#<field>` it names the password. `?id=` and the item's UUID, 32 hex digits, before `#` finds the item by its UUID whatever its name is now, such as `kp:///work/Stripe?id=46C9B1FFBD4ABC4BBB260C6190BAD20C#STRIPE_KEY`. |

Every character other than letters, digits, `-`, `.`, `_` and `~` is percent-encoded, so a reference holds no space, quote or separator of its own, and a title holding `/` stays one segment.

## Variable IDs

A project's variable reference may end with `?id=` and the variable's ID, such as `kp://acme-api/staging/DATABASE_URL?id=r7bw2kna`, or `kp://acme-api/DATABASE_URL?id=r7bw2kna` without a stage. The ID is the one the project's record in the vault gives that variable ([What keypaste keeps in a KeePass file](kdbx.md#project-records)): 6 to 16 lowercase letters and digits, unique in the vault. An item reference takes the item's UUID instead, as above; its field stays after `#`.

- A reference with an ID resolves by the ID first: to the field the ID names now, in the stage the reference names or the run chooses, and only within the project the reference names, or the project that had that name before a rename while no other project uses the name. When the variable, or its project, has been renamed since, it still resolves, and the app's prompt names the variable released.
- An ID the vault does not know, such as one from another vault, resolves by the name the reference spells.
- An ID the vault knows whose variable cannot be reached is refused, never resolved by its name, since the name may now hold another value; the whole run starts nothing and names the cause:
  - the ID names a variable of another project;
  - the reference names a project's name from before a rename, which another project uses now;
  - the name the reference spells still names a variable, and the ID names another one;
  - its variable was removed, or its item deleted;
  - its item is no longer in the project;
  - its field is gone from its item and keypaste could not tell what it became, which the app shows on the project and `keypaste project show` lists;
  - more than one variable claims the ID, as a record edited by hand can.

  Rename the field back, or copy the reference again in the app.
- A reference without an ID resolves by its name, as it always has.
- The app's Copy reference writes a reference with its ID: an item's with the item's UUID, and a variable's with the variable's ID, giving the project and its variables IDs the first time.

## Reference fields

A field whose whole value is a reference gives the value of the field it names, under that field's type and rule, as one credential whose prompt and audit line name both fields. To a standard field, keypaste writes KeePass's own form, `{REF:<T|U|P|A|N>@I:<UUID>}`, which KeePassXC also resolves; to a custom field, it writes the item reference above with the item's UUID, which other KeePass apps show as text. A custom field's name that is not a variable name is percent-encoded after `#`, such as `#Secret%20key`. A reference may lead through others, up to 10 deep. One whose item or field is missing, that leads back to itself, or that names its item by title, text or path rather than by UUID is refused, never given as its text; link it again or type its value in keypaste. Setting a field or a variable to a `kp://` reference without the item's UUID is refused.

## Where references go

- An agent's `run` tool takes references in its `env` ([The bridge and its tools](mcp.md#running-a-command-with-secrets---allow-run)). A project's variable is named with its stage, so the prompt you answer says which.
- `keypaste share` takes a reference in place of an item, and shares the field it names ([Share links](share-links.md)). A project's variable is named with its stage, so a link always shares the value you meant.
