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

	"go.yaml.in/yaml/v3"
)

const setupUsage = "Usage: placecontext setup [--output FILE] [--plain]\n"

var (
	errSetupCancelled = errors.New("setup cancelled")
	dnsLabel          = regexp.MustCompile(`^[a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?$`)
)

type setupPlan struct {
	APIVersion string           `yaml:"apiVersion"`
	Kind       string           `yaml:"kind"`
	Deployment string           `yaml:"deployment"`
	Database   string           `yaml:"database"`
	Port       int              `yaml:"port,omitempty"`
	Kubernetes *setupKubernetes `yaml:"kubernetes,omitempty"`
}

type setupKubernetes struct {
	ControlPlane string `yaml:"controlPlane"`
	Hostname     string `yaml:"hostname"`
	TLSSecret    string `yaml:"tlsSecret"`
}

type setupPrompter struct {
	input  *bufio.Scanner
	output io.Writer
	ui     *setupTerminal
}

func runSetup(args []string, input io.Reader, output io.Writer) error {
	flags := flag.NewFlagSet("setup", flag.ContinueOnError)
	flags.SetOutput(io.Discard)
	destination := flags.String("output", "", "new YAML plan file")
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
		err = prompt.ui.header("PlaceContext setup", "Plan a deployment without installing anything.")
	} else {
		_, err = fmt.Fprintln(output, "PlaceContext setup guide (plan only). Type 'cancel' at any prompt.")
	}
	if err != nil {
		return err
	}
	if err := prompt.plan(*destination); errors.Is(err, errSetupCancelled) {
		_, err := fmt.Fprintln(output, "Setup cancelled. Nothing was written or installed.")
		return err
	} else {
		return err
	}
}

func (p setupPrompter) plan(destination string) error {
	plan := setupPlan{APIVersion: "placecontext.io/v1", Kind: "DeploymentSetupPlan"}
	var err error
	plan.Deployment, err = p.choice("Deployment type (local/native/production)", "local", "native", "production")
	if err != nil {
		return err
	}
	switch plan.Deployment {
	case "local":
		plan.Database, err = p.choice("Database (bundled PostgreSQL is the supported local option)", "bundled-postgresql")
		if err != nil {
			return err
		}
		port, err := p.ask("Portal port (1-65535)", "7700", validSetupPort, "Enter a port from 1 to 65535.")
		if err != nil {
			return err
		}
		plan.Port, _ = strconv.Atoi(port)
	case "native":
		plan.Database, err = p.choice("Database (dedicated PostgreSQL with password authentication)", "dedicated-postgresql")
		if err != nil {
			return err
		}
		port, err := p.ask("Portal port (1024-65535)", "7700", func(value string) bool {
			number, err := strconv.Atoi(value)
			return err == nil && validNativeInstallPort(number) && strconv.Itoa(number) == value
		}, "Enter a port from 1024 to 65535.")
		if err != nil {
			return err
		}
		plan.Port, _ = strconv.Atoi(port)
	default:
		plan.Database, err = p.choice("External PostgreSQL (managed-postgresql/self-operated-postgresql)", "managed-postgresql", "self-operated-postgresql")
		if err != nil {
			return err
		}
		kube := new(setupKubernetes)
		if kube.ControlPlane, err = p.choice("Kubernetes control plane (managed/self-operated)", "managed", "self-operated"); err != nil {
			return err
		}
		if kube.Hostname, err = p.ask("Public DNS hostname", "", setupDNSName, "Enter a DNS hostname, without scheme, path or port."); err != nil {
			return err
		}
		if kube.TLSSecret, err = p.ask("TLS secret name in namespace placecontext", "placecontext-tls", setupDNSName, "Enter a lowercase Kubernetes Secret name."); err != nil {
			return err
		}
		plan.Kubernetes = kube
	}

	data, err := yaml.Marshal(plan)
	if err != nil {
		return errors.New("could not serialize the deployment setup plan")
	}
	if p.ui != nil {
		err = p.ui.preview(data, plan.nextSteps())
	} else {
		_, err = fmt.Fprintf(p.output, "\nDeployment plan (not applied):\n%s\n%s\n", data, plan.nextSteps())
	}
	if err != nil {
		return err
	}
	if destination == "" {
		return nil
	}
	answer, err := p.choice(fmt.Sprintf("Write this plan to %q? (yes/no)", destination), "no", "yes")
	if err != nil {
		return err
	}
	if answer == "no" {
		_, err = fmt.Fprintln(p.output, "Plan not saved.")
		return err
	}
	if err := writeNewOutput(destination, data); err != nil {
		return err
	}
	_, err = fmt.Fprintf(p.output, "Saved %q. Nothing was installed.\n", destination)
	return err
}

func (plan setupPlan) nextSteps() string {
	switch plan.Deployment {
	case "local":
		return fmt.Sprintf("Next steps:\n  For local/lab use only. The installer provisions k3d and bundled PostgreSQL.\n  Download the official installer: https://get.placecontext.io/install.sh\n  Review the installer, then run: bash ./install.sh --port %d", plan.Port)
	case "native":
		return fmt.Sprintf(`Next steps:
  Use Linux x64 or ARM64 with ASP.NET Core Runtime 10 and a dedicated PostgreSQL instance.
  Follow the database and startup requirements: https://github.com/bradlnz/placecontext/blob/main/deploy/release/native-runtime.md
  Install the host and CLI from a native-capable release without Docker or Kubernetes:
    placecontext install --native --port %d --confirm
  Set the database connection and Data Protection passphrase privately, then run the launcher printed by the installer.`, plan.Port)
	}
	kube := plan.Kubernetes
	nodes := "a managed control plane"
	managedFlag := " --managed-control-plane"
	if kube.ControlPlane == "self-operated" {
		nodes = "at least three Ready control-plane nodes"
		managedFlag = ""
	}
	return fmt.Sprintf(`Next steps:
  Use an existing Kubernetes cluster with %s and a Ready worker pool labelled placecontext-pool=shared.
  Configure DNS, Traefik, NetworkPolicy, metrics-server and the TLS secret.
  Set up external HA PostgreSQL with tested backups, HTTPS S3-compatible storage, and the required Kubernetes secrets.
  See the production checklist: https://github.com/bradlnz/placecontext/blob/main/deploy/release/README.md#production-on-kubernetes
  From a checksum-verified release bundle, review and run:
    ./install-production.sh --image "$(cat PRODUCTION_IMAGE)" --hostname %s --tls-secret %s%s`,
		nodes, kube.Hostname, kube.TLSSecret, managedFlag)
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
