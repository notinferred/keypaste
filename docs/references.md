# kp:// references

A `kp://` reference says where a value lives in a vault, never the value, so a file of references can be committed. `keypaste run` resolves each one when it starts a command.

## Forms

| Form | Names |
|---|---|
| `kp://<project>/<KEY>` | One variable of an environment, in the stage the run chooses, such as `kp://acme-api/DATABASE_URL`. |
| `kp://<project>/<stage>/<KEY>` | One variable of one stage of an environment, such as `kp://acme-api/staging/DATABASE_URL`. |
| `kp:///<group>/<title>#<field>` | One field of one item, by its group and title. Without `#<field>` it names the password. |

Every character other than letters, digits, `-`, `.`, `_` and `~` is percent-encoded, so a reference holds no space, quote or separator of its own, and a title holding `/` stays one segment.

## `.env.keypaste`

A `.env.keypaste` is a `.env` whose values are references:

```sh
keypaste env export acme-api -p staging > .env.keypaste
```

```
DATABASE_URL=kp://acme-api/staging/DATABASE_URL
```

The desktop app's Environments writes the same file with Edit › Export .env.keypaste…. Both write the stage-named form; edit a line to `kp://acme-api/DATABASE_URL` for one that follows the stage you choose. Run with it:

```sh
keypaste run --env-file .env.keypaste -- npm start
```

- Every reference resolves, or nothing starts.
- A stage-free reference takes the stage `-p` names. Without `-p`, in its environment's folder it takes the stage chosen in that terminal with `keypaste stage`, which needs keypaste's shell hook, or else the folder's saved stage. With no stage chosen, nothing starts and keypaste says how to choose one. So one committed file serves every stage. A protected stage such as `prod` is still asked about in the app or `keypaste approve` before anything is released, as when the file names it.
- A stage-named reference that lost its stage by mistake, such as `kp://acme-api/DATABASE_URL` written for `kp://acme-api/staging/DATABASE_URL`, is a valid stage-free reference: it resolves against the chosen stage rather than being refused. The line `keypaste run` prints names the stage it resolved.
- One file may hold both forms. A stage-named reference keeps its stage, unless `-p` moves every reference to its stage.
- A line whose value is not a reference passes through as written. Those literal values are listed before the vault opens, because a cloned repository's file can set a value such as `HTTPS_PROXY`.
- With no environment and no `--env-file`, `keypaste run` uses the `.env.keypaste` in the folder the app saved for an environment, and only when it names nothing but that environment's variables.

## Elsewhere

- An agent's `run` tool takes references in its `env` ([The bridge and its tools](mcp.md#running-a-command-with-secrets---allow-run)). An environment's variable is named with its stage, since an agent has no terminal or folder to choose one from.
- `keypaste share` takes a reference in place of an item, and shares the field it names ([Share links](share-links.md)). An environment's variable is named with its stage, so a link always shares the value you meant.

A reference file is only as trustworthy as whoever wrote it: read a cloned repository's `.env.keypaste` before you run with it ([THREATS](../THREATS.md) T-31).
