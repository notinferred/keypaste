// Reads each case's .env with godotenv and with compose-go, the library Docker Compose reads it with. Usage: env-readers <cases> <out>
package main

import (
	"encoding/json"
	"os"
	"path/filepath"

	compose "github.com/compose-spec/compose-go/v2/dotenv"
	"github.com/joho/godotenv"
)

func pick(values map[string]string, err error) []any {
	if err != nil {
		return []any{"error"}
	}
	picked := []any{nil, nil, nil}
	for i, key := range []string{"BEFORE", "KEY", "AFTER"} {
		if value, held := values[key]; held {
			picked[i] = value
		}
	}
	return picked
}

func main() {
	folders, err := os.ReadDir(os.Args[1])
	if err != nil {
		panic(err)
	}
	read := map[string]map[string][]any{"godotenv": {}, "docker-compose": {}}
	for _, folder := range folders {
		file := filepath.Join(os.Args[1], folder.Name(), ".env")
		read["godotenv"][folder.Name()] = pick(godotenv.Read(file))
		read["docker-compose"][folder.Name()] = pick(compose.Read(file))
	}
	text, err := json.Marshal(read)
	if err != nil {
		panic(err)
	}
	if err := os.WriteFile(os.Args[2], text, 0o600); err != nil {
		panic(err)
	}
}
