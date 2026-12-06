package main

import (
	"errors"
	"flag"
	"fmt"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"regexp"
	"runtime"
	"strconv"
)

const installUsage = "Usage: placecontext install --native [--version vX.Y.Z] [--install-dir DIR] [--port PORT] --confirm\n"

const installerURL = "https://get.placecontext.io/install.sh"

var stableInstallVersion = regexp.MustCompile(`^v?(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$`)

func runInstall(args []string, output io.Writer) error {
	flags := flag.NewFlagSet("install", flag.ContinueOnError)
	flags.SetOutput(io.Discard)
	native := flags.Bool("native", false, "install the Docker-free host")
	confirm := flags.Bool("confirm", false, "download and execute the official installer")
	version := flags.String("version", "latest", "native-capable release tag")
	destination := flags.String("install-dir", "", "install location")
	port := flags.Int("port", 7700, "loopback portal port")
	if err := flags.Parse(args); errors.Is(err, flag.ErrHelp) {
		_, err := fmt.Fprint(output, installUsage)
		return err
	} else if err != nil || flags.NArg() != 0 {
		return errors.New("invalid install arguments; see placecontext install --help")
	}
	if !*native {
		return errors.New("the CLI installer requires --native; use the deployment guide for cluster installation")
	}
	if !*confirm {
		return errors.New("nothing downloaded or installed; add --confirm to run the official installer")
	}
	if err := checkNativeInstallPlatform(); err != nil {
		return err
	}
	if *version != "latest" && !stableInstallVersion.MatchString(*version) {
		return errors.New("choose latest or a stable release tag such as v0.1.25")
	}
	if !validNativeInstallPort(*port) {
		return errors.New("native port must be between 1024 and 65535")
	}

	installerArgs := []string{"--native", "--version", *version, "--port", strconv.Itoa(*port)}
	if *destination != "" {
		installerArgs = append(installerArgs, "--install-dir", *destination)
	}
	return installOfficialRelease("native", installerArgs, os.Stdin, output)
}

func checkNativeInstallPlatform() error {
	if runtime.GOOS != "linux" || (runtime.GOARCH != "amd64" && runtime.GOARCH != "arm64") {
		return errors.New("native installation requires Linux x64 or ARM64")
	}
	return nil
}

func validNativeInstallPort(port int) bool {
	return port >= 1024 && port <= 65535
}

func installOfficialRelease(mode string, args []string, input io.Reader, output io.Writer) error {
	if _, err := exec.LookPath("bash"); err != nil {
		return errors.New("bash is required to run the PlaceContext installer")
	}
	temp, err := os.MkdirTemp("", "placecontext-install-")
	if err != nil {
		return fmt.Errorf("could not create installer workspace: %w", err)
	}
	defer os.RemoveAll(temp)

	script := filepath.Join(temp, "install.sh")
	fetch := exec.Command("curl", "--disable", "--fail", "--silent", "--show-error", "--location",
		"--proto", "=https", "--proto-redir", "=https", "--connect-timeout", "15", "--max-time", "60",
		"--output", script, installerURL)
	fetch.Stderr = os.Stderr
	if err := fetch.Run(); err != nil {
		return fmt.Errorf("could not download the official installer (curl is required): %w", err)
	}

	install := exec.Command("bash", append([]string{script}, args...)...)
	install.Stdin, install.Stdout, install.Stderr = input, output, os.Stderr
	if err := install.Run(); err != nil {
		return fmt.Errorf("%s installer did not complete: %w", mode, err)
	}
	return nil
}
