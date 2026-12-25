# A normal .env, kept up to date

keypaste can write a project's values to a normal `.env` in the project's folder and update it whenever a value changes, for each folder where you turn that on. Your program reads the file as it always did.

Unreleased, headed for 1.1.0: this part is built, and the screens that turn it on aren't yet.

The values are then on your disk, unencrypted. Any program running as you can read them without asking, an AI agent working in that folder included.

## What keypaste does to the file

- **When it writes.** Only the desktop app writes, and only while the vault is unlocked. A change made while it was locked, in a terminal, by an agent you allowed or on another computer reaches the file at the next unlock, or when the app merges the other program's save.
- **What it leaves alone.** Your comments, order, blank lines, `export`, line endings and any line whose value is the same stay exactly as they were. Only you can read the file afterwards.
- **What you change by hand.** keypaste writes nothing over a value you changed. It shows what differs, and you take the changes into keypaste or put keypaste's values back. If you remove the file, it stays removed until you ask for it again.
- **Another stage.** The file can hold another stage of the project. Every value of the stage before goes, and so does a comment that holds one. A name the new stage lacks, or has without a value, leaves the comment `# NAME has no value here (keypaste)` in its place.
- **A deleted project or stage.** Deleted here or on another computer, it leaves the file as it is, and keypaste stops updating it and says so. Restoring the project doesn't start that again: turn the file off and on. A rename changes nothing.
- **Git.** keypaste looks whether Git ignores the file, tracks it or has it in its history before you turn it on, and offers the `.gitignore` line. If Git would later commit the file and you haven't been told, keypaste stops writing it.
- **The log.** Each write is an `env_file` line in the [audit log](audit-log.md): the file, the project, the stage and the names, never a value.

## What the file doesn't hold

keypaste leaves these variables out and names them:

- a name whose item has no value yet; an empty line of your own, `NAME=`, stays as you wrote it;
- a one-time code, which changes every 30 seconds;
- a private key or a passkey, which keypaste gives to no program, and a File variable, which is a file rather than text. A private key already in your own file stays there until you change the stage;
- a value from an expired item, one that several items hold with different values until you pick one, and one with a KeePass placeholder keypaste can't fill in;
- two names in one stage that differ only in capitals, such as `API_KEY` and `api_key`;
- a value that programs read differently, below.

A linked field is written as the value it leads to.

## The names your program expects

A variable's name in keypaste is its name in the file, letter for letter: keypaste adds no prefix such as `VITE_` or `NEXT_PUBLIC_` and changes no capitals. Where your program expects another name for a value keypaste has, add a variable with that name and link it to the value. The file then holds both names, and they change together.

A name is made of the letters A to Z in either case, digits and `_`, and doesn't start with a digit. A `.env` with another name in it, such as `my.key` or `my-key`, can't be kept up to date: keypaste says which line it is and leaves the file as it is.

## Values that programs read differently

The programs that read a `.env` disagree about `$`, `\` and quotes. keypaste writes each value in a form that all the programs below read alike, and leaves out a value with none: one with `$` before a name, two backslashes together or one at the end, a single quote together with a double quote, a backslash or a backtick, or Windows line endings inside. 
**What the folder shows.** For a value with `$` or `\` that has no such form, keypaste looks in the folder's own files for what reads the `.env`, and runs nothing:

| Reader | Found in | Versions |
|---|---|---|
| Vite, Next.js, dotenv-expand | `package.json` | 4 to 8, 14 to 16, 10 to 13 |
| dotenv, `node --env-file` | `package.json` and its scripts | 15 to 18, any |
| python-dotenv | `requirements*.txt`, `pyproject.toml` | any |
| Ruby's dotenv | `Gemfile` | any |
| godotenv | `go.mod` | any |
| Docker Compose | a compose file | any |

If all it finds take one form alike, keypaste writes the value in it and names the reader and the variables it did that for. If they disagree, there are none, or the folder has a project or tool keypaste hasn't tested, such as a `composer.json`, the value is left out and named. You can say what reads the file, which counts before anything found. A reader the folder doesn't show, such as a script elsewhere, can read such a value differently.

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
