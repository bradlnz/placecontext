package main

import (
	"errors"
	"fmt"
	"io"
	"os"
	"os/exec"
	"path/filepath"
	"regexp"
	"strings"
	"unicode"
)

var productionImage = regexp.MustCompile("^ghcr[.]io/bradlnz/placecontext@sha256:[a-f0-9]{64}$")

func (p setupPrompter) installProduction(input io.Reader, bundle string) error {
	database, err := p.choice("External PostgreSQL (managed-postgresql/self-operated-postgresql)", "managed-postgresql", "self-operated-postgresql")
	if err != nil {
		return err
	}
	controlPlane, err := p.choice("Kubernetes control plane (managed/self-operated)", "managed", "self-operated")
	if err != nil {
		return err
	}
	host, err := p.ask("Public DNS hostname", "", setupDNSName, "Enter a DNS hostname, without scheme, path or port.")
	if err != nil {
		return err
	}
	tls, err := p.ask("TLS secret name in namespace placecontext", "placecontext-tls", setupDNSName, "Enter a lowercase Kubernetes Secret name.")
	if err != nil {
		return err
	}
	if bundle == "" {
		bundle, err = p.ask("Checksum-verified extracted release bundle directory", ".", func(value string) bool {
			return value != ""
		}, "Enter the directory containing install-production.sh.")
		if err != nil {
			return err
		}
	}
	root, err := filepath.Abs(bundle)
	if err != nil {
		return errors.New("could not resolve the release bundle directory")
	}
	script := filepath.Join(root, "install-production.sh")
	if file, err := os.Lstat(script); err != nil || !file.Mode().IsRegular() {
		return errors.New("production requires a checksum-verified extracted release bundle containing install-production.sh")
	}
	data, err := os.ReadFile(filepath.Join(root, "RUNTIME_IMAGE"))
	image := strings.TrimSpace(string(data))
	if err != nil || !productionImage.MatchString(image) {
		return errors.New("the release bundle does not contain a pinned PlaceContext production image")
	}

	kubectl, err := exec.LookPath("kubectl")
	if err != nil {
		return errors.New("kubectl is required to select a production cluster")
	}
	raw, err := exec.Command(kubectl, "config", "current-context").Output()
	context := strings.TrimSpace(string(raw))
	if err != nil || context == "" || strings.ContainsFunc(context, unicode.IsControl) {
		return errors.New("select a valid kubectl context before installing")
	}
	lines := []string{
		"Installation: production Kubernetes",
		fmt.Sprintf("Kubernetes context: %q", context), "Control plane: " + controlPlane,
		fmt.Sprintf("Release bundle: %q", root),
		"External PostgreSQL: " + database + " (uses the existing placecontext-db secret)",
		"Hostname: " + host, "TLS secret: " + tls,
		"This modifies the selected cluster. External PostgreSQL with verified TLS, object storage, and Kubernetes secrets must already be configured.",
	}
	if err := p.confirmInstallation(lines); err != nil {
		return err
	}

	args := []string{script, "--image", image, "--hostname", host, "--tls-secret", tls}
	if controlPlane == "managed" {
		args = append(args, "--managed-control-plane")
	}
	return runProductionInstaller(args, kubectl, context, input, p.output)
}

func runProductionInstaller(args []string, kubectl, context string, input io.Reader, output io.Writer) error {
	dir, err := os.MkdirTemp("", "placecontext-kubectl-")
	if err != nil {
		return fmt.Errorf("could not prepare the production installer: %w", err)
	}
	defer os.RemoveAll(dir)

	// The release script uses plain kubectl calls. Bind all of them to the confirmed context.
	const wrapper = "#!/bin/sh\nexec \"$PC_SETUP_KUBECTL\" --context \"$PC_SETUP_CONTEXT\" \"$@\"\n"
	if err := os.WriteFile(filepath.Join(dir, "kubectl"), []byte(wrapper), 0o700); err != nil {
		return fmt.Errorf("could not bind the installer to the selected Kubernetes context: %w", err)
	}
	cmd := exec.Command("bash", args...)
	cmd.Env = append(os.Environ(), "PATH="+dir+string(os.PathListSeparator)+os.Getenv("PATH"),
		"PC_SETUP_KUBECTL="+kubectl, "PC_SETUP_CONTEXT="+context)
	cmd.Stdin, cmd.Stdout, cmd.Stderr = input, output, os.Stderr
	if err := cmd.Run(); err != nil {
		return fmt.Errorf("production installer did not complete: %w", err)
	}
	return nil
}
