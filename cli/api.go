package main

import (
	"bytes"
	"errors"
	"fmt"
	"io"
	"mime"
	"net/http"
	"net/url"
	"os"
	"strings"
	"time"
)

const maxResponseBytes = 8_000_000

type managementAPI struct {
	origin, key string
	client      *http.Client
}

func newAPI(origin string, authenticated bool) (*managementAPI, error) {
	if origin == "" {
		return nil, errors.New("Set PLACECONTEXT_URL to the deployment origin or use --endpoint.")
	}
	badOrigin := errors.New("Use a plain HTTPS deployment origin (HTTP is allowed only on local loopback).")
	if strings.ContainsAny(origin, "\\?#") || strings.IndexFunc(origin, func(r rune) bool { return r <= 32 || r == 127 }) >= 0 {
		return nil, badOrigin
	}
	u, err := url.Parse(origin)
	if err != nil || u.User != nil || u.Hostname() == "" || u.Opaque != "" || (u.EscapedPath() != "" && u.EscapedPath() != "/") {
		return nil, badOrigin
	}
	host := strings.ToLower(u.Hostname())
	loopback := host == "localhost" || host == "127.0.0.1" || host == "::1"
	if u.Scheme != "https" && (u.Scheme != "http" || !loopback) {
		return nil, badOrigin
	}
	var key string
	if authenticated {
		key = os.Getenv("PLACECONTEXT_API_KEY")
		if key == "" || strings.IndexFunc(key, func(r rune) bool { return r <= 32 || r >= 127 }) >= 0 {
			return nil, errors.New("Set PLACECONTEXT_API_KEY to a valid management API credential.")
		}
	}
	transport := http.DefaultTransport.(*http.Transport).Clone()
	if loopback {
		transport.Proxy = nil
	}
	return &managementAPI{
		origin: strings.TrimSuffix(origin, "/"), key: key,
		client: &http.Client{Transport: transport, Timeout: 30 * time.Second, CheckRedirect: func(*http.Request, []*http.Request) error { return http.ErrUseLastResponse }},
	}, nil
}

func (a *managementAPI) request(method, route string, body []byte, output any) error {
	connectionError := errors.New("Could not complete the request; check the origin and deployment logs.")
	req, err := http.NewRequest(method, a.origin+route, bytes.NewReader(body))
	if err != nil {
		return connectionError
	}
	req.Header.Set("Accept", "application/json")
	if a.key != "" {
		req.Header.Set("X-Api-Key", a.key)
	}
	if body != nil {
		req.Header.Set("Content-Type", "application/json")
	}
	response, err := a.client.Do(req)
	if err != nil {
		return connectionError
	}
	defer response.Body.Close()
	if response.StatusCode < 200 || response.StatusCode >= 300 {
		hint := map[int]string{
			401: "Check the management API credential.",
			403: "This credential lacks project access or the required permissions.",
			404: "Check the project ID and whether this server supports the requested API.",
			409: "Definitions changed outside code sync. Review the drift; the CLI will not overwrite it.",
		}[response.StatusCode]
		if hint == "" {
			hint = "Check the deployment API logs for details."
		}
		return fmt.Errorf("API returned HTTP %d. %s", response.StatusCode, hint)
	}
	kind, _, err := mime.ParseMediaType(response.Header.Get("Content-Type"))
	if err != nil || kind != "application/json" {
		return errors.New("Expected a JSON response from the deployment API.")
	}
	result, err := io.ReadAll(io.LimitReader(response.Body, maxResponseBytes+1))
	if err != nil {
		return connectionError
	}
	if len(result) > maxResponseBytes {
		return errors.New("The deployment response exceeded the CLI size limit.")
	}
	if err := decodeJSON(result, output); err != nil {
		return errors.New("The deployment returned invalid JSON.")
	}
	return nil
}
