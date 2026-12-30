# The offline fixtures start thousands of processes, which Git Bash on Windows does slowly.
# ubuntu-24.04 matches the runner build.yml's checks job uses for the same scripts.
FROM ubuntu:24.04@sha256:541f4bc68ba6724c7bbf055e3f8e9fd1be134f690a5521a22e7904249ed82f09
RUN apt-get update \
  && apt-get install -y --no-install-recommends \
    bsdextrautils ca-certificates curl file git jq openssl python3 xxd zip \
  && rm -rf /var/lib/apt/lists/*
