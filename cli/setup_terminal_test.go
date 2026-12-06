package main

import (
	"bytes"
	"strings"
	"testing"
)

func TestSetupTerminalKeys(t *testing.T) {
	for _, tc := range []struct {
		input string
		want  int
	}{
		{"\x1b[A", setupKeyUp},
		{"\x1bOB", setupKeyDown},
		{"\x1b[1;2A", setupKeyUp},
		{"\x1b[C", 0},
		{"2", '2'},
		{"\r", '\r'},
		{"\x03", 3},
	} {
		t.Run(tc.input, func(t *testing.T) {
			got, err := readSetupKey(strings.NewReader(tc.input))
			if err != nil || got != tc.want {
				t.Fatalf("got %v, %v; want %v", got, err, tc.want)
			}
		})
	}
}

func TestSetupTerminalPreviewKeepsProductionCommandCopyable(t *testing.T) {
	var output bytes.Buffer
	ui := setupTerminal{output: &output, width: 80}
	plan := setupPlan{Deployment: "production", Kubernetes: &setupKubernetes{
		ControlPlane: "managed", Hostname: "example.test", TLSSecret: "placecontext-tls",
	}}
	if err := ui.preview([]byte("deployment: production\n"), plan.nextSteps()); err != nil {
		t.Fatal(err)
	}
	command := `    ./install-production.sh \
      --image "$(cat PRODUCTION_IMAGE)" \
      --hostname example.test \
      --tls-secret placecontext-tls \
      --managed-control-plane`
	if !strings.Contains(output.String(), command) {
		t.Fatalf("missing copyable command in:\n%s", output.String())
	}
}
