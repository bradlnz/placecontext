package main

import (
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

func TestManifestRejectsUnsafeShapesWithoutPrintingValues(t *testing.T) {
	for name, source := range map[string]string{
		"duplicate":      "version: 1\nversion: secret",
		"alias":          "a: &anchor 1\nb: *anchor",
		"unknown tag":    "value: !secret hidden",
		"multi-document": "---\nversion: 1\n---\nversion: 2",
		"nonfinite":      "secret: .inf",
		"date":           "secret: 2026-01-01",
		"deep":           "secret: " + strings.Repeat("[", 110) + "1" + strings.Repeat("]", 110),
		"oversized":      strings.Repeat(" ", maxManifestBytes+1),
	} {
		t.Run(name, func(t *testing.T) {
			path := filepath.Join(t.TempDir(), "manifest.yaml")
			if err := os.WriteFile(path, []byte(source), 0600); err != nil {
				t.Fatal(err)
			}
			_, _, err := readManifest(path)
			if err == nil || strings.Contains(err.Error(), "secret") {
				t.Fatalf("expected a safe local error, got %v", err)
			}
		})
	}
}

func TestRedirectCannotForwardCredential(t *testing.T) {
	dest := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		t.Error("redirect destination must not be contacted")
	}))
	defer dest.Close()
	source := httptest.NewServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Header.Get("X-Api-Key") != "fixture" {
			t.Error("missing local fixture credential")
		}
		http.Redirect(w, r, dest.URL, http.StatusTemporaryRedirect)
	}))
	defer source.Close()
	t.Setenv("PLACECONTEXT_API_KEY", "fixture")
	api, err := newAPI(source.URL, true)
	if err != nil {
		t.Fatal(err)
	}
	if err := api.request("GET", "/fake", nil, new(any)); err == nil || !strings.Contains(err.Error(), "HTTP 307") {
		t.Fatalf("expected redirect rejection, got %v", err)
	}
}

func TestNestedManifestValidation(t *testing.T) {
	const valid = `version: 8
package: orders
jobs:
  - key: calculate
    name: Calculate
    parameters: []
    defaults: {}
workflows:
  - key: parent
    name: Parent
    steps:
      - type: subWorkflow
        childWorkflow: child
        key: calculate
        nextStep: approve
      - type: humanInput
        key: approve
        instructions: Approve?
        responseField: approved
        nextStep: $end
  - key: child
    name: Child
    steps:
      - type: job
        job: calculate
`
	for _, tc := range []struct{ name, source, want string }{
		{"parent before child", valid, ""},
		{"with agents", valid + "agents:\n  - key: reviewer\n    name: Reviewer\n", ""},
		{"version gate", strings.Replace(valid, "version: 8", "version: 7", 1) + "agents:\n  - key: reviewer\n    name: Reviewer\n", "version 8"},
		{"missing child", strings.Replace(valid, "childWorkflow: child", "childWorkflow: missing", 1), "same manifest"},
		{"named step required", strings.Replace(valid, "        key: calculate\n", "", 1), "named step"},
		{"child field on job", strings.Replace(valid, "type: subWorkflow", "type: job", 1), "only be specified"},
		{"cycle", strings.Replace(valid, "childWorkflow: child", "childWorkflow: parent", 1), "automatically"},
		{"automatic cycle", strings.Replace(strings.Replace(valid, "childWorkflow: child", "childWorkflow: parent", 1), "type: humanInput", "type: job", 1), "cycle"},
		{"interactive child", strings.Replace(valid, "type: job\n        job: calculate", "type: agentInput\n        agentProvider: external", 1), "automatically"},
		{"delay in child", valid + "        delaySeconds: 5\n", "automatically"},
		{"no nested step", "version: 8\npackage: orders\njobs: []\nworkflows: []\n", "requires a sub-workflow"},
	} {
		t.Run(tc.name, func(t *testing.T) {
			path := filepath.Join(t.TempDir(), "manifest.yaml")
			if err := os.WriteFile(path, []byte(tc.source), 0600); err != nil {
				t.Fatal(err)
			}
			_, _, err := readManifest(path)
			if tc.want == "" {
				if err != nil {
					t.Fatal(err)
				}
			} else if err == nil || !strings.Contains(err.Error(), tc.want) {
				t.Fatalf("expected %q, got %v", tc.want, err)
			}
		})
	}
}

func TestNestedWorkflowDepthLimit(t *testing.T) {
	dependencies := map[string]workflowDependencies{}
	for i := byte('a'); i < 'h'; i++ {
		dependencies[string(i)] = workflowDependencies{children: []string{string(i + 1)}}
	}
	dependencies["h"] = workflowDependencies{}
	if err := validateWorkflowDependencies(dependencies); err != nil {
		t.Fatal(err)
	}
	dependencies["h"] = workflowDependencies{children: []string{"i"}}
	dependencies["i"] = workflowDependencies{}
	if err := validateWorkflowDependencies(dependencies); err == nil {
		t.Fatal("expected a ninth workflow level to be rejected")
	}
}
