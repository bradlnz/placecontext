package main

import (
	"errors"
	"fmt"
	"io"
	"os"
	"strings"

	"golang.org/x/term"
)

type setupTerminal struct {
	input  *os.File
	output io.Writer
	width  int
	step   int
	color  bool
}

func newSetupTerminal(input io.Reader, output io.Writer) *setupTerminal {
	in, inOK := input.(*os.File)
	out, outOK := output.(*os.File)
	if !inOK || !outOK || os.Getenv("TERM") == "dumb" || !term.IsTerminal(int(in.Fd())) {
		return nil
	}
	width, height, err := term.GetSize(int(out.Fd()))
	if err != nil || width < 54 || height < 12 || !term.IsTerminal(int(out.Fd())) {
		return nil
	}
	return &setupTerminal{input: in, output: output, width: width, color: os.Getenv("NO_COLOR") == ""}
}

func (t *setupTerminal) accent(s string) string {
	if !t.color {
		return s
	}
	return "\x1b[1;36m" + s + "\x1b[0m"
}

func (t *setupTerminal) header(title, description string) error {
	_, err := fmt.Fprintf(t.output, "\n%s\n%s\n%s\n",
		t.accent(title), description, strings.Repeat("─", min(t.width-2, 72)))
	return err
}

func (t *setupTerminal) section(question string) error {
	t.step++
	title, _, _ := strings.Cut(question, " (")
	_, err := fmt.Fprintf(t.output, "\n%s\n", t.accent(fmt.Sprintf("STEP %02d  %s", t.step, title)))
	return err
}

func (t *setupTerminal) preview(data []byte, steps string) error {
	if err := t.header("Review your plan", "Preview only. Nothing has been applied."); err != nil {
		return err
	}
	steps = strings.Replace(steps, "Next steps:", t.accent("Next steps"), 1)
	// Keep each flag on a copyable continuation line, rather than wrapping it mid-word.
	const command = "    ./install-production.sh "
	before, args, hasCommand := strings.Cut(steps, command)
	before = strings.TrimSuffix(before, "\n")
	lines := strings.Split(before, "\n")
	for i := 1; i < len(lines); i++ {
		lines[i] = wrapSetupLine(lines[i], t.width-2)
	}
	steps = strings.Join(lines, "\n")
	if hasCommand {
		steps += "\n" + strings.TrimRight(command, " ") + strings.ReplaceAll(" "+args, " --", " \\\n      --")
	}
	_, err := fmt.Fprintf(t.output, "%s\n%s\n", data, steps)
	return err
}

func wrapSetupLine(line string, limit int) string {
	if len(line) <= limit {
		return line
	}
	var rows []string
	current := " "
	for _, word := range strings.Fields(line) {
		if len(current) > 1 && len(current)+1+len(word) > limit {
			rows = append(rows, current)
			current = "   "
		}
		current += " " + word
	}
	return strings.Join(append(rows, current), "\n")
}

func (t *setupTerminal) choose(question string, options []string) (string, error) {
	if err := t.section(question); err != nil {
		return "", err
	}
	if len(options) == 1 {
		_, err := fmt.Fprintf(t.output, "  %s (required for this mode)\n", options[0])
		return options[0], err
	}
	if _, err := fmt.Fprintln(t.output, "  ↑/↓ or number · Enter to continue · Ctrl+C to cancel"); err != nil {
		return "", err
	}

	fd := int(t.input.Fd())
	state, err := term.MakeRaw(fd)
	if err != nil {
		return "", err
	}
	defer term.Restore(fd, state)

	index := 0
	draw := func(refresh bool) error {
		if refresh {
			if _, err := fmt.Fprintf(t.output, "\x1b[%dA", len(options)); err != nil {
				return err
			}
		}
		for i, option := range options {
			option = setupOptionLabel(option)
			cursor := " "
			if i == index {
				cursor = "›"
				option = t.accent(option)
			}
			if _, err := fmt.Fprintf(t.output, "\r\x1b[2K  %s %d. %s\r\n", cursor, i+1, option); err != nil {
				return err
			}
		}
		return nil
	}
	if err := draw(false); err != nil {
		return "", err
	}

	for {
		key, err := readSetupKey(t.input)
		if errors.Is(err, io.EOF) {
			return "", errSetupCancelled
		}
		if err != nil {
			return "", err
		}
		switch {
		case key == '\r' || key == '\n':
			return options[index], nil
		case key == 3 || key == 4:
			return "", errSetupCancelled
		case key == setupKeyUp:
			index = (index + len(options) - 1) % len(options)
		case key == setupKeyDown:
			index = (index + 1) % len(options)
		case key >= '1' && key < '1'+len(options):
			index = key - '1'
		default:
			continue
		}
		if err := draw(true); err != nil {
			return "", err
		}
	}
}

func setupOptionLabel(option string) string {
	switch option {
	case "local":
		return "Local lab · Docker and bundled PostgreSQL"
	case "native":
		return "Native · no Docker or Kubernetes"
	case "production":
		return "Production · existing Kubernetes cluster"
	}
	return option
}

const (
	setupKeyUp = 256 + iota
	setupKeyDown
)

func readSetupKey(input io.Reader) (int, error) {
	var b [1]byte
	read := func() (int, error) {
		_, err := io.ReadFull(input, b[:])
		return int(b[0]), err
	}
	key, err := read()
	if err != nil || key != 27 {
		return key, err
	}
	prefix, err := read()
	if err != nil || prefix != '[' && prefix != 'O' {
		return prefix, err
	}
	for {
		last, err := read()
		if err != nil || last == 3 || last == 4 {
			return last, err
		}
		if last >= '@' && last <= '~' {
			switch last {
			case 'A':
				return setupKeyUp, nil
			case 'B':
				return setupKeyDown, nil
			default:
				return 0, nil
			}
		}
	}
}
