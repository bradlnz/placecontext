package main

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"math"
	"os"
	"regexp"
	"strings"
	"unicode/utf8"

	"go.yaml.in/yaml/v3"
)

const (
	maxManifestBytes    = 2_000_000
	subWorkflowVersion  = 8
	maxSubWorkflowDepth = 8
	subWorkflowStepType = "subWorkflow"
)

var (
	uuidPattern = regexp.MustCompile(`^[A-Fa-f0-9]{8}-[A-Fa-f0-9]{4}-[A-Fa-f0-9]{4}-[A-Fa-f0-9]{4}-[A-Fa-f0-9]{12}$`)
	keyPattern  = regexp.MustCompile(`^[A-Za-z][A-Za-z0-9_.-]{0,119}$`)
	toolPattern = regexp.MustCompile(`^[A-Za-z0-9_.-]{1,200}$`)
)

func readManifest(path string) (map[string]any, []byte, error) {
	unreadable := errors.New("Could not read a single valid UTF-8 YAML code manifest.")
	f, err := os.Open(path)
	if err != nil {
		return nil, nil, unreadable
	}
	defer f.Close()
	raw, err := io.ReadAll(io.LimitReader(f, maxManifestBytes+1))
	if err != nil || !utf8.Valid(raw) {
		return nil, nil, unreadable
	}
	if len(raw) > maxManifestBytes {
		return nil, nil, errors.New("The YAML manifest exceeds the server's 2 MB request limit.")
	}
	decoder := yaml.NewDecoder(bytes.NewReader(raw))
	var node yaml.Node
	if decoder.Decode(&node) != nil || len(node.Content) != 1 || decoder.Decode(new(yaml.Node)) != io.EOF {
		return nil, nil, unreadable
	}
	data, err := jsonValue(node.Content[0], 0)
	if err != nil {
		return nil, nil, err
	}
	manifest, _ := data.(map[string]any)
	if manifest["kind"] == inventoryKind {
		return nil, nil, errors.New("A project inventory is for review, not apply. Supply an authored SDK code manifest.")
	}
	if err := validateManifest(manifest); err != nil {
		return nil, nil, err
	}
	body, err := json.Marshal(manifest)
	if err != nil || len(body) > maxManifestBytes {
		return nil, nil, errors.New("The manifest's JSON exceeds the server's 2 MB request limit.")
	}
	return manifest, body, nil
}

func jsonValue(node *yaml.Node, depth int) (any, error) {
	if depth > 100 {
		return nil, errors.New("The document exceeded supported nesting limits.")
	}
	invalid := errors.New("Manifest values must be JSON-compatible. Quote dates and use finite numbers.")
	switch node.Kind {
	case yaml.AliasNode:
		return nil, errors.New("YAML aliases are not supported in manifests.")
	case yaml.MappingNode:
		if node.Tag != "!!map" {
			break
		}
		output := make(map[string]any)
		for i := 0; i < len(node.Content); i += 2 {
			k := node.Content[i]
			if _, exists := output[k.Value]; k.Kind != yaml.ScalarNode || k.Tag != "!!str" || exists {
				return nil, errors.New("YAML mapping keys must be strings and unique.")
			}
			v, err := jsonValue(node.Content[i+1], depth+1)
			if err != nil {
				return nil, err
			}
			output[k.Value] = v
		}
		return output, nil
	case yaml.SequenceNode:
		if node.Tag != "!!seq" {
			break
		}
		output := make([]any, 0, len(node.Content))
		for _, child := range node.Content {
			v, err := jsonValue(child, depth+1)
			if err != nil {
				return nil, err
			}
			output = append(output, v)
		}
		return output, nil
	case yaml.ScalarNode:
		switch node.Tag {
		case "!!str":
			return node.Value, nil
		case "!!null", "!!bool", "!!int", "!!float":
			var value any
			if node.Decode(&value) != nil {
				break
			}
			switch n := value.(type) {
			case nil, bool, int, int64, uint64:
				return value, nil
			case float64:
				if !math.IsNaN(n) && !math.IsInf(n, 0) {
					return n, nil
				}
			}
		}
	}
	return nil, invalid
}

func shape(value any, required, optional, label string) (map[string]any, error) {
	row, ok := value.(map[string]any)
	bad := fmt.Errorf("Unexpected or missing fields in a %s; use the SDK code manifest schema.", label)
	if !ok || row == nil {
		return nil, bad
	}
	for _, key := range strings.Fields(required) {
		if _, ok := row[key]; !ok {
			return nil, bad
		}
	}
	allowed := " " + required + " " + optional + " "
	for key := range row {
		if strings.ContainsAny(key, " \r\t\n") || key == "" || !strings.Contains(allowed, " "+key+" ") {
			return nil, bad
		}
	}
	return row, nil
}

func validateManifest(m map[string]any) error {
	if _, err := shape(m, "version package jobs workflows", "queues agents", "code manifest"); err != nil {
		return err
	}
	version, ok := m["version"].(int)
	if !ok || version < 1 || version > subWorkflowVersion {
		return errors.New("The manifest version must be an integer from 1–8.")
	}
	if key, ok := m["package"].(string); !ok || !keyPattern.MatchString(key) {
		return errors.New("The manifest package must be a valid SDK package key.")
	}
	for _, list := range []struct {
		label    string
		limit    int
		optional bool
	}{{"jobs", 200, false}, {"workflows", 100, false}, {"queues", 100, true}, {"agents", 32, true}} {
		if m[list.label] == nil && list.optional {
			continue
		}
		rows, ok := m[list.label].([]any)
		if !ok || len(rows) > list.limit {
			return fmt.Errorf("The manifest %s must be a list of at most %d objects.", list.label, list.limit)
		}
	}
	if count(m["queues"]) > 0 && version < 5 {
		return errors.New("Queue definitions require manifest version 5 or later.")
	}
	if version < 7 && count(m["agents"]) > 0 || version == 7 && count(m["agents"]) == 0 {
		return errors.New("Agent definitions are required in manifest version 7 and not supported in earlier versions.")
	}
	for _, def := range []struct{ key, label, required, optional string }{
		{"queues", "queue", "key workflow name", "enabled messageTtlSeconds receiptRetentionDays maxAttempts retryDelaySeconds deliveryDelaySeconds"},
		{"agents", "agent", "key name", "instructions parentKey modelConnectionId model workflowAccess tableAccess sourceAccess artifactAccess workflowKeys mcpConnectionIds sourceCapabilities"},
	} {
		rows, _ := m[def.key].([]any)
		for _, row := range rows {
			if _, err := shape(row, def.required, def.optional, def.label); err != nil {
				return err
			}
		}
	}
	for _, row := range m["jobs"].([]any) {
		job, err := shape(row, "key name parameters defaults", "description retryCount retryDelaySeconds", "job")
		if err != nil {
			return err
		}
		params, ok := job["parameters"].([]any)
		_, defaultsOK := job["defaults"].(map[string]any)
		if !ok || !defaultsOK {
			return errors.New("A job requires an object of defaults and a list of parameters.")
		}
		for _, param := range params {
			if _, err := shape(param, "name", "label required type options", "job parameter"); err != nil {
				return err
			}
		}
	}
	hasMCP, hasSubWorkflow := false, false
	graph := make(map[string]workflowDependencies)
	for _, row := range m["workflows"].([]any) {
		workflow, err := shape(row, "key name steps", "description", "workflow")
		if err != nil {
			return err
		}
		steps, ok := workflow["steps"].([]any)
		if !ok || len(steps) < 1 || len(steps) > 200 {
			return errors.New("A workflow requires 1–200 steps.")
		}
		key, _ := workflow["key"].(string)
		dependencies := workflowDependencies{}
		if version == subWorkflowVersion {
			if !keyPattern.MatchString(key) {
				return errors.New("Workflow keys must be valid SDK keys.")
			}
			if _, exists := graph[key]; exists {
				return errors.New("Workflow keys must be unique.")
			}
		}
		for _, row := range steps {
			step, err := shape(row, "type", "job instructions responseField responseType agentProvider connectionId model agentId when key nextStep elseStep delaySeconds responseTimeoutSeconds onTimeoutStep mcp agentKey childWorkflow", "workflow step")
			if err != nil {
				return err
			}
			for _, gate := range []struct {
				version int
				fields  string
			}{
				{2, "key nextStep elseStep"}, {3, "delaySeconds"}, {4, "responseTimeoutSeconds onTimeoutStep"}, {6, "mcp"}, {7, "agentKey"}, {subWorkflowVersion, "childWorkflow"},
			} {
				for _, key := range strings.Fields(gate.fields) {
					if step[key] != nil && version < gate.version {
						return fmt.Errorf("Step field %s requires manifest version %d or later.", key, gate.version)
					}
				}
			}
			if step["type"] == subWorkflowStepType {
				if version != subWorkflowVersion {
					return errors.New("Sub-workflow steps require manifest version 8.")
				}
				child, err := validateSubWorkflowStep(step)
				if err != nil {
					return err
				}
				hasSubWorkflow = true
				dependencies.children = append(dependencies.children, child)
			} else if step["childWorkflow"] != nil {
				return errors.New("ChildWorkflow can only be specified on a sub-workflow step.")
			}
			dependencies.interactive = dependencies.interactive || requiresInteractiveExecution(step)
			if step["mcp"] != nil {
				hasMCP = true
				if err := validateMCP(step["mcp"]); err != nil {
					return err
				}
			}
		}
		if version == subWorkflowVersion {
			graph[key] = dependencies
		}
	}
	if version == 6 && !hasMCP {
		return errors.New("Manifest version 6 requires a step MCP restriction.")
	}
	if version == subWorkflowVersion {
		if !hasSubWorkflow {
			return errors.New("Manifest version 8 requires a sub-workflow step.")
		}
		return validateWorkflowDependencies(graph)
	}
	return nil
}

func validateSubWorkflowStep(step map[string]any) (string, error) {
	key, _ := step["key"].(string)
	if strings.TrimSpace(key) == "" {
		return "", errors.New("A sub-workflow requires a named step.")
	}
	child, _ := step["childWorkflow"].(string)
	if !keyPattern.MatchString(child) {
		return "", errors.New("A sub-workflow needs a valid child workflow key.")
	}
	for _, field := range []string{"job", "instructions", "responseField", "agentId", "connectionId", "model", "agentKey", "mcp", "responseTimeoutSeconds", "onTimeoutStep"} {
		if step[field] != nil {
			return "", errors.New("A sub-workflow step cannot declare a job, agent, or response timeout.")
		}
	}
	return child, nil
}

type workflowDependencies struct {
	children    []string
	interactive bool
}

func requiresInteractiveExecution(step map[string]any) bool {
	if step["delaySeconds"] != nil || step["type"] == "humanInput" {
		return true
	}
	if step["type"] != "agentInput" && step["type"] != "agentTask" {
		return false
	}
	// Automatic is the manifest default when agentProvider is omitted.
	provider := step["agentProvider"]
	return provider != nil && provider != "automatic" && provider != "jev"
}

func validateWorkflowDependencies(graph map[string]workflowDependencies) error {
	invalidDepth := errors.New("Sub-workflows cannot form a cycle or nest more than eight levels.")
	visiting := make(map[string]bool)
	heights := make(map[string]int)
	var visit func(string) (int, error)
	visit = func(key string) (int, error) {
		if height := heights[key]; height > 0 {
			return height, nil
		}
		if visiting[key] || len(visiting) >= maxSubWorkflowDepth {
			return 0, invalidDepth
		}
		visiting[key] = true
		height := 1
		for _, child := range graph[key].children {
			target, exists := graph[child]
			if !exists {
				return 0, errors.New("A child workflow must be declared in the same manifest.")
			}
			if target.interactive {
				return 0, errors.New("Sub-workflows must run automatically. Put waits and requests for human or external agent input in the parent workflow.")
			}
			childHeight, err := visit(child)
			if err != nil {
				return 0, err
			}
			height = max(height, 1+childHeight)
		}
		if height > maxSubWorkflowDepth {
			return 0, invalidDepth
		}
		delete(visiting, key)
		heights[key] = height
		return height, nil
	}
	for key := range graph {
		if _, err := visit(key); err != nil {
			return err
		}
	}
	return nil
}

func validateMCP(value any) error {
	binding, err := shape(value, "connectionId tools", "", "step MCP restriction")
	if err != nil {
		return err
	}
	if _, err := inventoryUUID(binding["connectionId"]); err != nil {
		return err
	}
	invalid := errors.New("Step MCP restrictions require 1–32 distinct literal tool names.")
	tools, ok := binding["tools"].([]any)
	if !ok || len(tools) < 1 || len(tools) > 32 {
		return invalid
	}
	seen := make(map[string]bool)
	for _, value := range tools {
		tool, ok := value.(string)
		if !ok || !toolPattern.MatchString(tool) || seen[tool] {
			return invalid
		}
		seen[tool] = true
	}
	return nil
}
