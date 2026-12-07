terraform {
  required_version = ">= 1.5"

  required_providers {
    google = {
      source  = "hashicorp/google"
      version = "~> 6.0"
    }
  }
}

provider "google" {
  project = var.project_id
}

variable "project_id" {
  description = "Existing, billing-enabled Google Cloud project with the Compute Engine API enabled."
  type        = string
}

variable "zone" {
  description = "Compute Engine zone, for example australia-southeast1-a."
  type        = string

  validation {
    condition     = can(regex("^[a-z]+-[a-z]+[0-9]+-[a-z]$", var.zone))
    error_message = "Enter a Compute Engine zone such as australia-southeast1-a."
  }
}

variable "name" {
  description = "Resource name prefix. Use a different value for each evaluation stack in the project."
  type        = string
  default     = "placecontext-eval"

  validation {
    condition     = can(regex("^[a-z][a-z0-9-]{0,29}[a-z0-9]$", var.name))
    error_message = "Choose 2–31 lowercase letters, digits and hyphens, starting with a letter and not ending with a hyphen."
  }
}

variable "ssh_client_cidr" {
  description = "Your current public IPv4 address followed by /32. Only this address can reach SSH."
  type        = string

  validation {
    condition     = can(cidrnetmask(var.ssh_client_cidr)) && endswith(var.ssh_client_cidr, "/32")
    error_message = "Enter a single IPv4 address using /32."
  }
}

variable "ssh_public_key" {
  description = "A single OpenSSH public key line (never the private key)."
  type        = string

  validation {
    condition     = can(regex("^(ssh-ed25519|ssh-rsa|ecdsa-sha2-nistp(256|384|521)) [A-Za-z0-9+/]+={0,2}( [^\r\n]+)?$", trimspace(var.ssh_public_key)))
    error_message = "Supply one valid OpenSSH public-key line."
  }
}

variable "bootstrap_url" {
  description = "Immutable GitHub Raw URL of the evaluation bootstrap script."
  type        = string
  default     = "https://raw.githubusercontent.com/bradlnz/placecontext/9785990ae8539bab769408bd55595e6634d221ad/deploy/evaluation/bootstrap.sh"

  validation {
    condition     = can(regex("^https://raw\\.githubusercontent\\.com/bradlnz/placecontext/[0-9a-f]{40}/deploy/evaluation/bootstrap\\.sh$", var.bootstrap_url))
    error_message = "Use the PlaceContext evaluation bootstrap URL pinned to a full lowercase commit SHA."
  }
}

variable "bootstrap_sha256" {
  description = "SHA-256 digest of the bootstrap script at that commit."
  type        = string
  default     = "22739b8fd76c5f1a005dfdc6836c475b41c2a41ae5b6d6b80fc4d31d2c4ed178"

  validation {
    condition     = can(regex("^[0-9a-f]{64}$", var.bootstrap_sha256))
    error_message = "Enter a 64-character lowercase hexadecimal SHA-256 digest."
  }
}

locals {
  region   = join("-", slice(split("-", var.zone), 0, 2))
  ssh_user = "placecontext"
}

resource "google_compute_network" "evaluation" {
  name                    = "${var.name}-network"
  auto_create_subnetworks = false
}

resource "google_compute_subnetwork" "evaluation" {
  name          = "${var.name}-subnet"
  region        = local.region
  ip_cidr_range = "10.137.0.0/24"
  network       = google_compute_network.evaluation.id
}

resource "google_compute_firewall" "ssh" {
  name          = "${var.name}-ssh"
  network       = google_compute_network.evaluation.id
  direction     = "INGRESS"
  source_ranges = [var.ssh_client_cidr]
  target_tags   = ["${var.name}-ssh"]

  allow {
    protocol = "tcp"
    ports    = ["22"]
  }
}

resource "google_compute_instance" "evaluation" {
  name         = var.name
  zone         = var.zone
  machine_type = "e2-standard-2"
  tags         = ["${var.name}-ssh"]

  # Google-managed encryption at rest is the default. The disk is deleted with
  # this disposable VM. No service account is attached to the instance.
  boot_disk {
    auto_delete = true

    initialize_params {
      image = "ubuntu-os-cloud/ubuntu-2404-lts-amd64"
      size  = 40
      type  = "pd-balanced"
    }
  }

  network_interface {
    subnetwork = google_compute_subnetwork.evaluation.id

    access_config {
      network_tier = "STANDARD"
    }
  }

  shielded_instance_config {
    enable_secure_boot          = true
    enable_vtpm                 = true
    enable_integrity_monitoring = true
  }

  metadata = {
    enable-oslogin         = "FALSE"
    block-project-ssh-keys = "TRUE"
    ssh-keys               = "${local.ssh_user}:${trimspace(var.ssh_public_key)}"
  }

  metadata_startup_script = <<-BASH
    #!/bin/bash
    set -euo pipefail
    install -d -m 0700 /var/lib/placecontext-evaluation
    exec 9>/var/lib/placecontext-evaluation/bootstrap.lock
    flock -n 9 || exit 0
    test ! -e /var/lib/placecontext-evaluation/ready || exit 0
    if ! command -v curl >/dev/null 2>&1; then
      apt-get -o DPkg::Lock::Timeout=300 update
      DEBIAN_FRONTEND=noninteractive apt-get -o DPkg::Lock::Timeout=300 install -y ca-certificates curl
    fi
    umask 077
    script="$(mktemp)"
    trap 'rm -f "$script"' EXIT
    curl --fail --silent --show-error --retry 3 --proto '=https' \
      --output "$script" '${var.bootstrap_url}'
    printf '%s  %s\n' '${var.bootstrap_sha256}' "$script" | sha256sum --check --status
    bash "$script"
    touch /var/lib/placecontext-evaluation/ready
  BASH
}

output "ssh_tunnel" {
  description = "After bootstrap succeeds, run this on your computer and open http://127.0.0.1:7700."
  value       = "ssh -N -o ExitOnForwardFailure=yes -L 7700:127.0.0.1:7700 ${local.ssh_user}@${google_compute_instance.evaluation.network_interface[0].access_config[0].nat_ip}"
}
