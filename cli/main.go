package main

import (
	"bytes"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"io"
	"os"
	"strings"

	"go.yaml.in/yaml/v3"
)

const usage = `Usage: placecontext [--endpoint ORIGIN] COMMAND
  setup [--plain] [--version TAG] [--install-dir DIR] [--release-bundle DIR]
  install --native [--version vX.Y.Z] [--install-dir DIR] [--port PORT] --confirm
  deployment status
  project export --project UUID [--output FILE]
  code validate MANIFEST
  code apply MANIFEST --project UUID --confirm
  jobs push MANIFEST --project UUID --confirm
`

func main() {
	if err := run(os.Args[1:], os.Stdin, os.Stdout); err != nil {
		fmt.Fprintln(os.Stderr, "placecontext:", err)
		os.Exit(1)
	}
}

func run(args []string, input io.Reader, output io.Writer) error {
	global := flag.NewFlagSet("placecontext", flag.ContinueOnError)
	global.SetOutput(output)
	global.Usage = func() { fmt.Fprint(output, usage) }
	endpoint := global.String("endpoint", os.Getenv("PLACECONTEXT_URL"), "deployment origin")
	if err := global.Parse(args); err != nil {
		if errors.Is(err, flag.ErrHelp) {
			return nil
		}
		return errors.New("invalid global arguments")
	}
	args = global.Args()
	if len(args) > 0 {
		switch args[0] {
		case "setup":
			return runSetup(args[1:], input, output)
		case "install":
			return runInstall(args[1:], output)
		}
	}
	if len(args) < 2 {
		return errors.New("choose a command; see placecontext --help")
	}
	command, args := args[0]+" "+args[1], args[2:]
	flags := flag.NewFlagSet(command, flag.ContinueOnError)
	flags.SetOutput(io.Discard)
	var path, target, destination string
	var confirm bool
	switch command {
	case "code validate", "code apply", "jobs push":
		if len(args) == 1 && (args[0] == "-h" || args[0] == "--help") {
			fmt.Fprint(output, usage)
			return nil
		}
		if len(args) == 0 || strings.HasPrefix(args[0], "-") {
			return errors.New("supply a manifest filename before any options")
		}
		path, args = args[0], args[1:]
		if command != "code validate" {
			flags.StringVar(&target, "project", "", "project UUID")
			flags.BoolVar(&confirm, "confirm", false, "confirm sync")
		}
	case "project export":
		flags.StringVar(&target, "project", "", "project UUID")
		flags.StringVar(&destination, "output", "", "new output file")
	case "deployment status":
	default:
		return errors.New("unknown command; see placecontext --help")
	}
	if err := flags.Parse(args); errors.Is(err, flag.ErrHelp) {
		fmt.Fprint(output, usage)
		return nil
	} else if err != nil || flags.NArg() != 0 {
		return errors.New("unexpected or invalid command arguments; see placecontext --help")
	}
	if path != "" {
		manifest, body, err := readManifest(path)
		if err != nil {
			return err
		}
		if command == "code validate" {
			fmt.Fprintln(output, "YAML shape is valid. Server compatibility and workflow semantics were not checked.")
			return nil
		}
		if command == "jobs push" && (count(manifest["jobs"]) == 0 || count(manifest["workflows"])+count(manifest["queues"])+count(manifest["agents"]) != 0) {
			return errors.New("jobs push requires at least one job and no workflows, queues or agents; use code apply for complete manifests")
		}
		if !confirm {
			return errors.New("Nothing sent. Add --confirm to sync the authored manifest.")
		}
		id, err := projectID(target)
		if err != nil {
			return err
		}
		api, err := newAPI(*endpoint, true)
		if err != nil {
			return err
		}
		var result struct {
			Package string
			Items   []struct{ Status string }
		}
		if err := api.request("POST", "/api/v1/projects/"+id+"/code/sync?overwrite=false", body, &result); err != nil {
			return err
		}
		statuses := map[string]int{"created": 0, "updated": 0, "unchanged": 0}
		for _, item := range result.Items {
			if _, ok := statuses[item.Status]; !ok {
				return errors.New("The sync request was sent, but the outcome is unrecognized. Check the server before retrying.")
			}
			statuses[item.Status]++
		}
		if result.Items == nil || result.Package != manifest["package"] || len(result.Items) != count(manifest["jobs"])+count(manifest["workflows"])+count(manifest["queues"])+count(manifest["agents"]) {
			return errors.New("The sync request was sent, but the response does not match it. Check the server before retrying.")
		}
		fmt.Fprintf(output, "%d created, %d updated, %d unchanged\n", statuses["created"], statuses["updated"], statuses["unchanged"])
		return nil
	}
	if command == "deployment status" {
		api, err := newAPI(*endpoint, false)
		if err != nil {
			return err
		}
		var status string
		if err := api.request("GET", "/healthz", nil, &status); err != nil {
			return err
		}
		if status != "ok" {
			return errors.New("The deployment did not pass the liveness probe.")
		}
		fmt.Fprintln(output, "PlaceContext liveness probe: ok")
		return nil
	}
	id, err := projectID(target)
	if err != nil {
		return err
	}
	api, err := newAPI(*endpoint, true)
	if err != nil {
		return err
	}
	var data inventory
	if err := api.request("GET", "/api/v1/projects/"+id+"/definition-inventory", nil, &data); err != nil {
		return err
	}
	if err := data.validate(id); err != nil {
		return err
	}
	b, err := yaml.Marshal(data)
	if err != nil {
		return errors.New("Could not serialize the project inventory.")
	}
	if destination == "" {
		_, err = output.Write(b)
		return err
	}
	return writeNewOutput(destination, b)
}

func writeNewOutput(destination string, b []byte) error {
	f, err := os.OpenFile(destination, os.O_WRONLY|os.O_CREATE|os.O_EXCL, 0600)
	if err != nil {
		return errors.New("Could not create the output file; existing files are never replaced.")
	}
	_, writeErr := io.Copy(f, bytes.NewReader(b))
	closeErr := f.Close()
	if writeErr != nil || closeErr != nil {
		return errors.New("Could not write the output file.")
	}
	return nil
}

func count(x any) int { entries, _ := x.([]any); return len(entries) }

func projectID(s string) (string, error) {
	s = strings.ToLower(s)
	if !uuidPattern.MatchString(s) || s == "00000000-0000-0000-0000-000000000000" {
		return "", errors.New("Expected a nonempty project or resource UUID.")
	}
	return s, nil
}

func decodeJSON(data []byte, output any) error {
	decoder := json.NewDecoder(bytes.NewReader(data))
	if err := decoder.Decode(output); err != nil {
		return err
	}
	if decoder.Decode(new(any)) != io.EOF {
		return errors.New("extra JSON")
	}
	return nil
}
