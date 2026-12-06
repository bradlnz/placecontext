package main

import (
	"bufio"
	"errors"
	"flag"
	"fmt"
	"io"
	"regexp"
	"strconv"
	"strings"
)

const setupUsage = "Usage: placecontext setup [--plain] [--version TAG] [--install-dir DIR] [--release-bundle DIR]\n"

var (
	errSetupCancelled = errors.New("setup cancelled")
	dnsLabel          = regexp.MustCompile(`^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$`)
)

type setupPrompter struct {
	input  *bufio.Scanner
	output io.Writer
	ui     *setupTerminal
}

func runSetup(args []string, input io.Reader, output io.Writer) error {
	flags := flag.NewFlagSet("setup", flag.ContinueOnError)
	flags.SetOutput(io.Discard)
	version := flags.String("version", "latest", "official release version for local and native installs")
	destination := flags.String("install-dir", "", "local or native installation directory")
	bundle := flags.String("release-bundle", "", "verified, extracted production release bundle")
	plain := flags.Bool("plain", false, "use line-by-line prompts")
	if err := flags.Parse(args); errors.Is(err, flag.ErrHelp) {
		_, err = fmt.Fprint(output, setupUsage)
		return err
	} else if err != nil || flags.NArg() != 0 {
		return errors.New("invalid setup arguments; see placecontext setup --help")
	}

	prompt := setupPrompter{input: bufio.NewScanner(input), output: output}
	if !*plain {
		prompt.ui = newSetupTerminal(input, output)
	}
	var err error
	if prompt.ui != nil {
		err = prompt.ui.header("PlaceContext setup", "Choose how to install PlaceContext.")
	} else {
		_, err = fmt.Fprintln(output, "PlaceContext guided installer. Type 'cancel' at any prompt.")
	}
	if err != nil {
		return err
	}
	if err := prompt.install(input, *version, *destination, *bundle); errors.Is(err, errSetupCancelled) {
		_, err := fmt.Fprintln(output, "Setup cancelled. No installer was started.")
		return err
	} else {
		return err
	}
}

func (p setupPrompter) install(input io.Reader, version, destination, bundle string) error {
	deployment, err := p.choice("Deployment type (local/native/production)", "local", "native", "production")
	if err != nil {
		return err
	}
	if deployment == "production" {
		if version != "latest" || destination != "" {
			return errors.New("production uses --release-bundle, not --version or --install-dir")
		}
		return p.installProduction(input, bundle)
	}
	if bundle != "" {
		return errors.New("--release-bundle is only for production")
	}
	if version != "latest" && !stableInstallVersion.MatchString(version) {
		return errors.New("choose latest or a stable release tag such as v0.1.26")
	}

	database := "bundled-postgresql"
	databasePrompt := "Database (bundled PostgreSQL is the supported local option)"
	portPrompt, portWarning, validPort := "Portal port (1-65535)", "Enter a port from 1 to 65535.", validSetupPort
	detail := "The local installer can install Docker and k3d, may require administrator access, and starts a loopback portal with bundled PostgreSQL."
	if deployment == "native" {
		if err := checkNativeInstallPlatform(); err != nil {
			return err
		}
		database, databasePrompt = "dedicated-postgresql", "Database (use your own dedicated PostgreSQL)"
		portPrompt, portWarning = "Portal port (1024-65535)", "Enter a port from 1024 to 65535."
		validPort = func(value string) bool {
			number, err := strconv.Atoi(value)
			return err == nil && validNativeInstallPort(number) && strconv.Itoa(number) == value
		}
		detail = "The installer installs the host and CLI. The launcher requires ASP.NET Core Runtime 10, your PostgreSQL connection, and a private Data Protection key. It does not start the portal."
	}
	if _, err := p.choice(databasePrompt, database); err != nil {
		return err
	}
	port, err := p.ask(portPrompt, "7700", validPort, portWarning)
	if err != nil {
		return err
	}
	lines := []string{"Installation: " + deployment, "Database: " + database, "Portal port: " + port, "Release: " + version, detail}
	if destination != "" {
		lines = append(lines, fmt.Sprintf("Install location: %q", destination))
	}
	if err := p.confirmInstallation(lines); err != nil {
		return err
	}
	args := []string{"--version", version, "--port", port}
	if deployment == "native" {
		args = append(args, "--native")
	}
	if destination != "" {
		args = append(args, "--install-dir", destination)
	}
	return installOfficialRelease(deployment, args, input, p.output)
}

func (p setupPrompter) confirmInstallation(lines []string) error {
	var err error
	if p.ui != nil {
		err = p.ui.summary(lines)
	} else {
		_, err = fmt.Fprintf(p.output, "\nReview installation (not started):\n%s\n", strings.Join(lines, "\n"))
	}
	if err != nil {
		return err
	}
	answer, err := p.choice("Install now? (yes/no)", "no", "yes")
	if err != nil {
		return err
	}
	if answer != "yes" {
		return errSetupCancelled
	}
	return nil
}

func (p setupPrompter) choice(question, fallback string, alternatives ...string) (string, error) {
	options := append([]string{fallback}, alternatives...)
	if p.ui != nil {
		return p.ui.choose(question, options)
	}
	return p.ask(question, fallback, func(input string) bool {
		for _, option := range options {
			if input == option {
				return true
			}
		}
		return false
	}, "Choose: "+strings.Join(options, ", ")+".")
}

func (p setupPrompter) ask(question, fallback string, valid func(string) bool, warning string) (string, error) {
	if p.ui != nil {
		if err := p.ui.section(question); err != nil {
			return "", err
		}
		question = "Value"
	}
	for {
		label := question
		if fallback != "" {
			label += " [" + fallback + "]"
		}
		if _, err := fmt.Fprint(p.output, label+": "); err != nil {
			return "", err
		}
		if !p.input.Scan() {
			if err := p.input.Err(); err != nil {
				return "", fmt.Errorf("could not read setup input: %w", err)
			}
			return "", errSetupCancelled
		}
		answer := strings.TrimSpace(p.input.Text())
		if strings.EqualFold(answer, "cancel") {
			return "", errSetupCancelled
		}
		if answer == "" {
			answer = fallback
		}
		if valid(answer) {
			return answer, nil
		}
		if _, err := fmt.Fprintln(p.output, warning); err != nil {
			return "", err
		}
	}
}

func validSetupPort(port string) bool {
	number, err := strconv.Atoi(port)
	return err == nil && number >= 1 && number <= 65535 && strconv.Itoa(number) == port
}

func setupDNSName(name string) bool {
	if name == "" || len(name) > 253 {
		return false
	}
	for _, label := range strings.Split(name, ".") {
		if !dnsLabel.MatchString(label) {
			return false
		}
	}
	return true
}
