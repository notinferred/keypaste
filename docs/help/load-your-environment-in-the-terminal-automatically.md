# Load your project in the terminal automatically

Have your terminal pick up a project's variables, the keys and settings your code reads such as `DATABASE_URL`, when you go into its folder, and drop them when you leave.

**Before you start:**

- A project in keypaste holding your variables, under **Projects** in the sidebar.
- zsh, bash or fish on a Mac or Linux, or PowerShell on Windows.

## Tell keypaste where the code lives

1. In **Projects**, choose your project.
2. Choose **⋯ › Export .env.keypaste…** and save the file in your code's folder. Or, in a terminal in that folder, type `keypaste project use <project>`.

The file names the project and holds no value, so it's safe to commit. The folder uses the `dev` stage unless you choose another with `keypaste stage`.

## Add one line to your terminal

1. Open **Settings › General**. Under **Shell hook**, keypaste shows the line for your shell.
2. If it says a terminal can't run keypaste yet, link the keypaste command first, as it offers.
3. Copy the line, paste it at the end of the file keypaste names, such as `~/.zshrc`, and save the file. keypaste never edits it for you.
4. Open a new terminal window.

## Use it

1. Keep keypaste open with your vault unlocked.
2. In the terminal, go into the folder, such as `cd ~/code/shop`.
3. The first time on this computer, keypaste asks whether that folder uses the project: click **Allow this folder**. Then, the first time in each terminal window, it asks, naming the project, the stage, the variables and the folder. Click **Allow in this terminal**.

Everything you start in that terminal now gets the variables, and leaving the folder removes them. The terminal loads them again without asking each time it comes back, until keypaste locks or quits, which removes them too, at your next prompt or command. If you change a value in keypaste, the terminal gets it at its next command.

To use another stage in this terminal, type `keypaste stage staging`.

## If it doesn't work

- **Nothing loads.** Check that keypaste is unlocked and that you opened a new terminal after adding the line. A command you start while it's locked is told that it starts without the variables.
- **You clicked Deny.** That terminal doesn't ask again until it leaves the folder. Go out and back in.
- **`prod` doesn't load.** A protected stage never loads on its own. Run one command with it instead: `keypaste run --stage prod -- npm start`.
- **An AI tool started there doesn't get the variables.** That's on purpose: keypaste holds them back from `claude`, `codex`, `cursor-agent` and `aider` started in that terminal.

## Related

- [Use your vault's env in a project](../replace-dotenv.md)
- [Connect an AI tool](connect-an-ai-tool.md)
- [Full details](../cli/hook.md): every shell, what never loads, and the limits
