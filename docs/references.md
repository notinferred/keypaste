# kp:// references

A `kp://` reference says where a value lives in a vault, never the value, so a file of references can be committed. `keypaste run` resolves each one when it starts a command.

## Forms

| Form | Names |
|---|---|
| `kp://<project>/<KEY>` | One variable of a project, in the stage the run chooses, such as `kp://acme-api/DATABASE_URL`. |
| `kp://<project>/<stage>/<KEY>` | One variable of one stage of a project, such as `kp://acme-api/staging/DATABASE_URL`. |
| `kp:///<group>/<title>#<field>` | One field of one item, by its group and title. Without `#<field>` it names the password. |

Every character other than letters, digits, `-`, `.`, `_` and `~` is percent-encoded, so a reference holds no space, quote or separator of its own, and a title holding `/` stays one segment.

## Variable IDs

A project's variable reference may end with `?id=` and the variable's ID, such as `kp://acme-api/staging/DATABASE_URL?id=r7bw2kna`, or `kp://acme-api/DATABASE_URL?id=r7bw2kna` without a stage. The ID is the one the project's record in the vault gives that variable ([What keypaste keeps in a KeePass file](kdbx.md#project-records)): 6 to 16 lowercase letters and digits, unique in the vault. An item reference takes no ID; its field stays after `#`.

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
- The app's Copy reference, Copy references and Export .env.keypaste, and `keypaste project export`, write each reference with its ID, giving the project and its variables IDs the first time. While another keypaste has the vault open, `keypaste project export` cannot save new IDs, so it writes references without the IDs the vault lacks and says how many.

## `.env.keypaste`

A `.env.keypaste` is a `.env` whose values are references:

```sh
keypaste project export acme-api --stage staging > .env.keypaste
```

```
DATABASE_URL=kp://acme-api/staging/DATABASE_URL?id=r7bw2kna
```

The desktop app's Projects writes the same file with Edit › Export .env.keypaste…. Both write the stage-named form; edit a line to `kp://acme-api/DATABASE_URL?id=r7bw2kna` for one that follows the stage you choose. Run with it:

```sh
keypaste run --env-file .env.keypaste -- npm start
```

- Every reference resolves, or nothing starts.
- A stage-free reference takes the stage `--stage` names. Without `--stage`, in its project's folder it takes the stage chosen in that terminal with `keypaste stage`, which needs keypaste's shell hook, or else the folder's saved stage. With no stage chosen, nothing starts and keypaste says how to choose one. So one committed file serves every stage. A protected stage such as `prod` is still asked about in the app before anything is released, as when the file names it.
- A stage-named reference that lost its stage by mistake, such as `kp://acme-api/DATABASE_URL` written for `kp://acme-api/staging/DATABASE_URL`, is a valid stage-free reference: it resolves against the chosen stage rather than being refused. The line `keypaste run` prints names the stage it resolved.
- One file may hold both forms. A stage-named reference keeps its stage, unless `--stage` moves every reference to its stage.
- A line whose value is not a reference passes through as written. Those literal values are listed before the vault opens, because a cloned repository's file can set a value such as `HTTPS_PROXY`.
- With no project and no `--env-file`, `keypaste run` uses the `.env.keypaste` in the folder the app saved for a project, and only when it names nothing but that project's variables.

## Elsewhere

- An agent's `run` tool takes references in its `env` ([The bridge and its tools](mcp.md#running-a-command-with-secrets---allow-run)). A project's variable is named with its stage, since an agent has no terminal or folder to choose one from.
- `keypaste share` takes a reference in place of an item, and shares the field it names ([Share links](share-links.md)). A project's variable is named with its stage, so a link always shares the value you meant.

A reference file is only as trustworthy as whoever wrote it: read a cloned repository's `.env.keypaste` before you run with it ([THREATS](../THREATS.md) T-31).
