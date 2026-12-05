# keypaste approve

keypaste 1.0.1 removed `keypaste approve`. The keypaste app is the only thing that answers agents: open it and unlock your vault, and each agent's request is asked there ([How approvals work](../approvals.md)). `keypaste approve`, and `keypaste agent` and `keypaste mcp serve`, which pointed to it, now say the keypaste app answers agents and to open it, run nothing and exit 1. The names stay reserved, so no later command takes them.

A computer with only the CLI keeps every command except answering agents. With the vault open in no app, an agent's request is refused and the agent is told to ask you to open keypaste to answer, and `keypaste run` opens the vault itself with the master password ([keypaste run](run.md#where-the-values-come-from)).

`keypaste mcp` still accepts `--approver` and the other flags 1.0.0's `setup` wrote into AI tools' configurations, so connected agents keep working once the app is open.
