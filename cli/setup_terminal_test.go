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

func TestSetupTerminalSummaryShowsConfirmation(t *testing.T) {
	var output bytes.Buffer
	ui := setupTerminal{output: &output, width: 54}
	if err := ui.summary([]string{"Database: bundled PostgreSQL", "This description should wrap at word boundaries in narrow terminals."}); err != nil {
		t.Fatal(err)
	}
	for _, value := range []string{"Review installation", "Confirm to run the installer.", "Database: bundled PostgreSQL", "narrow terminals."} {
		if !strings.Contains(output.String(), value) {
			t.Fatalf("missing %q in:\n%s", value, output.String())
		}
	}
}
