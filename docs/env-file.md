# A normal .env, kept up to date

keypaste can write a project's values to a normal `.env` in the project's folder and update it whenever a value changes, for each folder where you turn that on. Your program reads the file as it always did.

Unreleased, headed for 1.1.0: this part is built, and the screens that turn it on aren't yet.

The values are then on your disk, unencrypted. Any program running as you can read them without asking, an AI agent working in that folder included.

## What keypaste does to the file

- **When it writes.** Only the desktop app writes, and only while the vault is unlocked. A change made while it was locked, in a terminal, by an agent you allowed or on another computer reaches the file at the next unlock, or when the app merges the other program's save.
- **What it leaves alone.** Your comments, order, blank lines, `export`, line endings and any line whose value is the same stay exactly as they were. Only you can read the file afterwards.
- **What you change by hand.** keypaste writes nothing over a value you changed. It shows what differs, and you take the changes into keypaste or put keypaste's values back. If you remove the file, it stays removed until you ask for it again.
- **Another stage.** The file can hold another stage of the project. Every value of the stage before goes, and so does a comment that holds one of its secrets. A name the new stage lacks, or has without a value, loses its line; a note you wrote beside it stays as a comment. Switched back, its line comes back in keypaste's form.
- **A restored vault or a copy.** Each computer remembers what you chose on it. When the vault says something else, as a restored backup, a copy of the vault or one you moved may, or when another folder is at the path, keypaste writes nothing and asks you to confirm. A backup from before you turned a file on doesn't have it: keypaste says this vault doesn't keep it, and you turn it on again or stop. Values the file has and the backup doesn't are imported first, so turning it on loses none.
- **Other files.** Vite, Next.js and others also read files such as `.env.local` and `.env.development`, after `.env`. keypaste names those here that give a variable another value, and changes none of them.
- **While it writes.** For a moment the new file lies in a folder beside it named `.env.keypaste-` and more, which Git never takes. The two then change places in one step, so a save from your editor at that moment isn't lost.
- **A deleted project or stage.** Deleted here or on another computer, it leaves the file as it is, and keypaste stops updating it and says so. Restoring the project doesn't start that again: turn the file off and on. A rename changes nothing.
- **Git.** keypaste looks whether Git ignores the file, tracks it or has it in its history before you turn it on, and offers the `.gitignore` line. If Git would later commit the file and you haven't been told, keypaste stops writing it.
- **The log.** Each write is an `env_file` line in the [audit log](audit-log.md): the file, the project, the stage and the names, never a value.

## What the file doesn't hold

keypaste leaves these variables out and names them:

- a name whose item has no value yet; an empty line of your own, `NAME=`, stays as you wrote it;
- a one-time code, which changes every 30 seconds;
- a passkey, and a File variable, which is a file rather than text;
- a value from an expired item, one that several items hold with different values until you pick one, and one with a KeePass placeholder keypaste can't fill in;
- two names in one stage that differ only in capitals, such as `API_KEY` and `api_key`;
- a value that programs read differently, below.

When a value in the file changes to one it can't hold, the file stays as it was, all of it, and keypaste asks: say what reads the file, give the variable another value, or go on without it.

A linked field is written as the value it leads to.

A private key is written like any other value. keypaste says so once, when it first goes into a folder's file. An agent that asks keypaste for one is still answered by your [rules](policy.md).

## The names your program expects

A variable's name in keypaste is its name in the file, letter for letter: keypaste adds no prefix such as `VITE_` or `NEXT_PUBLIC_` and changes no capitals. Where your program expects another name for a value keypaste has, add a variable with that name and link it to the value. The file then holds both names, and they change together.

A name is made of the letters A to Z in either case, digits and `_`, and doesn't start with a digit. A `.env` with another name in it, such as `my.key` or `my-key`, can't be kept up to date: keypaste says which line it is and leaves the file as it is.

## Values that programs read differently

The programs that read a `.env` disagree about `$`, `\` and quotes. keypaste writes each value in a form that all the programs below read alike, and leaves out a value with none: one with `$` before a name or after a backslash, two backslashes together or one at the end, a single quote together with a double quote, a backslash, a backtick or most uses of `$`, or Windows line endings inside.

**What the folder shows.** For a value with `$` or `\` that has no such form, keypaste looks in the folder's own files for what reads the `.env`, and runs nothing:

| Reader | Found in | Versions |
|---|---|---|
| Vite, Next.js, dotenv-expand | `package.json` | 4 to 8, 14 to 16, 10 to 13 |
| dotenv, `node --env-file` | `package.json` and its scripts | 15 to 18, any |
| python-dotenv | `requirements*.txt`, `pyproject.toml` | any |
| Ruby's dotenv | `Gemfile` | any |
| godotenv | `go.mod` | any |
| Docker Compose | a compose file | any |

If all it finds take one form alike, keypaste writes the value in it and names the reader and the variables it did that for. If they disagree, there are none, or the folder has a project or tool keypaste hasn't tested, such as a `composer.json`, the value is left out and named, and keypaste offers what it did find for you to confirm. What you say reads the file counts before anything found. A reader the folder doesn't show, such as a script elsewhere, can read such a value differently.

A value left out isn't in the file, so your program doesn't get it. Two things help:

- Give it another value: a new password without these characters.
- Write its line in the file yourself, as your program reads it. Where keypaste reads the same value from it, the line stays as you wrote it until the value changes.

These programs read every value keypaste wrote exactly, on Linux, macOS and Windows:

| Program | Version |
|---|---|
| dotenv (npm) | 18.0.10 |
| dotenv-expand (npm) | 12.0.3 |
| Vite | 8.4.6 |
| Next.js (`@next/env`) | 16.5.3 |
| Node.js, `node --env-file` | 22 |
| python-dotenv | 1.2.4 |
| dotenv (Ruby) | 3.2.0 |
| godotenv | 1.5.1 |
| compose-go, which Docker Compose reads it with | 2.18.0 |
| bash, `source .env` | the system's |

Other programs should work too, because the file is an ordinary `.env`. [verify-env-readers.sh](../scripts/verify-env-readers.sh) runs these again every week and before each release.

A shell takes a Windows line ending as part of the value, so a file with Windows line endings can't be sourced in bash, whoever wrote it.
