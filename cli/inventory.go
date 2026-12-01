package main

import (
	"errors"
	"sort"
)

const inventoryKind = "ProjectDefinitionInventory"

type inventory map[string]any

type field struct {
	name, kind string
}

func inventoryFields(value any, required, optional []field) (map[string]any, error) {
	raw, ok := value.(map[string]any)
	result := map[string]any{}
	invalid := errors.New("The project inventory does not match the expected schema.")
	if !ok {
		return nil, invalid
	}
	check := func(f field) bool {
		v := raw[f.name]
		var valid bool
		switch f.kind {
		case "string":
			_, valid = v.(string)
		case "bool":
			_, valid = v.(bool)
		case "object":
			_, valid = v.(map[string]any)
		case "array":
			_, valid = v.([]any)
		case "number":
			_, valid = v.(float64)
		case "int":
			n, ok := v.(float64)
			valid = ok && n == float64(int32(n))
		}
		if valid {
			result[f.name] = v
		}
		return valid
	}
	for _, f := range required {
		if !check(f) {
			return nil, invalid
		}
	}
	for _, f := range optional {
		if raw[f.name] != nil && !check(f) {
			return nil, invalid
		}
	}
	return result, nil
}

func inventoryUUID(value any) (string, error) {
	id, _ := value.(string)
	return projectID(id)
}

func inventoryStage(value any, depth int) (map[string]any, error) {
	if depth > 100 {
		return nil, errors.New("The document exceeded supported nesting limits.")
	}
	stage, err := inventoryFields(value, []field{{"jobIds", "array"}}, []field{
		{"key", "string"}, {"nextStep", "string"}, {"elseStep", "string"}, {"gateKind", "string"},
		{"delaySeconds", "number"}, {"actionKind", "string"}, {"referencedWorkflows", "array"}, {"elseStages", "array"},
	})
	if err != nil {
		return nil, err
	}
	for _, key := range []string{"jobIds", "referencedWorkflows"} {
		if items, ok := stage[key].([]any); ok {
			for i, item := range items {
				items[i], err = inventoryUUID(item)
				if err != nil {
					return nil, err
				}
			}
		}
	}
	if children, ok := stage["elseStages"].([]any); ok {
		for i, child := range children {
			children[i], err = inventoryStage(child, depth+1)
			if err != nil {
				return nil, err
			}
		}
	}
	return stage, nil
}

func (data *inventory) validate(target string) error {
	response, err := inventoryFields(map[string]any(*data), []field{
		{"apiVersion", "string"}, {"kind", "string"}, {"project", "object"}, {"jobs", "array"}, {"workflows", "array"},
	}, nil)
	if err != nil {
		return err
	}
	if response["apiVersion"] != "placecontext.io/v1" || response["kind"] != inventoryKind {
		return errors.New("Unsupported project inventory version.")
	}
	project, err := inventoryFields(response["project"], []field{{"id", "string"}, {"path", "string"}, {"name", "string"}}, nil)
	if err != nil {
		return err
	}
	projectID, err := inventoryUUID(project["id"])
	if err != nil {
		return err
	}
	if projectID != target {
		return errors.New("The deployment returned a different project. Nothing was exported.")
	}
	response["project"] = project
	for _, key := range []string{"jobs", "workflows"} {
		rows := response[key].([]any)
		records := make([]map[string]any, 0, len(rows))
		for _, row := range rows {
			columns := []field{{"id", "string"}, {"name", "string"}}
			var optional []field
			if key == "jobs" {
				columns = append(columns, field{"mapSourceKind", "string"}, field{"concurrencyLimit", "int"},
					field{"allowNetworkEgress", "bool"}, field{"allowApiInvocation", "bool"}, field{"retryCount", "int"}, field{"retryDelaySeconds", "int"})
				optional = []field{{"reduceSourceKind", "string"}}
			} else {
				columns = append(columns, field{"stages", "array"})
			}
			record, err := inventoryFields(row, columns, optional)
			if err != nil {
				return err
			}
			record["id"], err = inventoryUUID(record["id"])
			if err != nil {
				return err
			}
			if stages, ok := record["stages"].([]any); ok {
				for i, stage := range stages {
					stages[i], err = inventoryStage(stage, 0)
					if err != nil {
						return err
					}
				}
			}
			records = append(records, record)
		}
		sort.Slice(records, func(i, j int) bool { return records[i]["id"].(string) < records[j]["id"].(string) })
		response[key] = records
	}
	*data = response
	return nil
}
