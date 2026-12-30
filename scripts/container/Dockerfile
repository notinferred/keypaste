# The offline fixtures start thousands of processes, which Git Bash on Windows does slowly.
# ubuntu-24.04 matches the runner build.yml's checks job uses for the same scripts.
FROM ubuntu:24.04@sha256:261d8cb462e9e7dba34577fd5e443220b1d9cc650157958bbab4523a5c5124e2
RUN apt-get update \
  && apt-get install -y --no-install-recommends \
    bsdextrautils ca-certificates curl file git jq openssl python3 xxd zip \
  && rm -rf /var/lib/apt/lists/*
