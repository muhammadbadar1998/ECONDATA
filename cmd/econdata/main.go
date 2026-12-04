package main

import (
	"os"

	"github.com/muhammadbadar1998/econdata/internal/cli"
)

func main() {
	os.Exit(cli.Run(os.Args[1:], os.Stdout, os.Stderr, nil))
}
