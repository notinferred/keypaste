import json, os, sys
from dotenv import load_dotenv
load_dotenv(override="--override" in sys.argv)
for n in ["APP_NAME", "DATABASE_URL", "API_TOKEN", "QUOTED", "HASH", "SPACE_HASH", "MULTI", "ONLY_DEV", "api_url", "NEW_KEY"]:
    print(f"GOT {n}={json.dumps(os.environ[n]) if n in os.environ else '<missing>'}")
