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
