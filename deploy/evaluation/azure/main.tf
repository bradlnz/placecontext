terraform {
  required_version = ">= 1.6.0"

  required_providers {
    azurerm = {
      source  = "hashicorp/azurerm"
      version = "~> 4.0"
    }
  }
}

provider "azurerm" {
  features {}
  subscription_id = var.subscription_id
}

variable "subscription_id" {
  description = "Azure subscription ID to deploy into."
  type        = string
  nullable    = false

  validation {
    condition     = can(regex("^[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}$", var.subscription_id))
    error_message = "Provide an Azure subscription ID in UUID format."
  }
}

variable "location" {
  description = "Azure region supporting the Ubuntu 24.04 x64 image and Standard_D2s_v5."
  type        = string
  nullable    = false
}

variable "resource_group_suffix" {
  description = "Unique lowercase suffix for the evaluation stack in this subscription."
  type        = string
  nullable    = false

  validation {
    condition     = can(regex("^[a-z0-9][a-z0-9-]{0,18}[a-z0-9]$", var.resource_group_suffix))
    error_message = "Use 2 to 20 lowercase letters, numbers, or hyphens, beginning and ending with a letter or number."
  }
}

variable "ssh_public_key" {
  description = "OpenSSH RSA public key for the VM administrator (not the private key)."
  type        = string
  nullable    = false

  validation {
    condition     = can(regex("^ssh-rsa [A-Za-z0-9+/]+=*( [^\r\n]*)?$", trimspace(var.ssh_public_key)))
    error_message = "Provide a single OpenSSH RSA public key, beginning with ssh-rsa."
  }
}

variable "ssh_source_cidr" {
  description = "Your public IPv4 address followed by /32. SSH is only allowed from this address."
  type        = string
  nullable    = false

  validation {
    condition     = can(cidrnetmask(var.ssh_source_cidr)) && can(regex("^[0-9.]+/32$", var.ssh_source_cidr))
    error_message = "Provide exactly one IPv4 address in /32 format."
  }
}

variable "bootstrap_url" {
  description = "Commit-pinned HTTPS URL for the PlaceContext evaluation bootstrap script."
  type        = string
  default     = "https://raw.githubusercontent.com/bradlnz/placecontext/9785990ae8539bab769408bd55595e6634d221ad/deploy/evaluation/bootstrap.sh"
  nullable    = false

  validation {
    condition     = can(regex("^https://raw\\.githubusercontent\\.com/bradlnz/placecontext/[0-9a-fA-F]{40}/deploy/evaluation/bootstrap\\.sh$", var.bootstrap_url))
    error_message = "Use the PlaceContext evaluation bootstrap URL pinned to a 40-character Git commit SHA."
  }
}

variable "bootstrap_sha256" {
  description = "SHA-256 of the pinned bootstrap script, obtained from the release instructions."
  type        = string
  default     = "22739b8fd76c5f1a005dfdc6836c475b41c2a41ae5b6d6b80fc4d31d2c4ed178"
  nullable    = false

  validation {
    condition     = can(regex("^[0-9a-fA-F]{64}$", var.bootstrap_sha256))
    error_message = "Provide the 64-character SHA-256 hex digest of the bootstrap script."
  }
}

locals {
  name           = "placecontext-eval-${var.resource_group_suffix}"
  admin_username = "azureuser"
}

resource "azurerm_resource_group" "evaluation" {
  name     = local.name
  location = var.location
}

resource "azurerm_virtual_network" "evaluation" {
  name                = local.name
  resource_group_name = azurerm_resource_group.evaluation.name
  location            = azurerm_resource_group.evaluation.location
  address_space       = ["10.80.0.0/16"]
}

resource "azurerm_subnet" "evaluation" {
  name                 = "evaluation"
  resource_group_name  = azurerm_resource_group.evaluation.name
  virtual_network_name = azurerm_virtual_network.evaluation.name
  address_prefixes     = ["10.80.1.0/24"]
}

resource "azurerm_network_security_group" "evaluation" {
  name                = local.name
  resource_group_name = azurerm_resource_group.evaluation.name
  location            = azurerm_resource_group.evaluation.location

  security_rule {
    name                       = "SSHFromOperator"
    priority                   = 100
    direction                  = "Inbound"
    access                     = "Allow"
    protocol                   = "Tcp"
    source_port_range          = "*"
    destination_port_range     = "22"
    source_address_prefix      = var.ssh_source_cidr
    destination_address_prefix = "*"
  }

  security_rule {
    name                       = "DenyOtherInbound"
    priority                   = 110
    direction                  = "Inbound"
    access                     = "Deny"
    protocol                   = "*"
    source_port_range          = "*"
    destination_port_range     = "*"
    source_address_prefix      = "*"
    destination_address_prefix = "*"
  }
}

resource "azurerm_public_ip" "evaluation" {
  name                = local.name
  resource_group_name = azurerm_resource_group.evaluation.name
  location            = azurerm_resource_group.evaluation.location
  allocation_method   = "Static"
  sku                 = "Standard"
}

resource "azurerm_network_interface" "evaluation" {
  name                = local.name
  resource_group_name = azurerm_resource_group.evaluation.name
  location            = azurerm_resource_group.evaluation.location

  ip_configuration {
    name                          = "evaluation"
    subnet_id                     = azurerm_subnet.evaluation.id
    private_ip_address_allocation = "Dynamic"
    public_ip_address_id          = azurerm_public_ip.evaluation.id
  }
}

resource "azurerm_network_interface_security_group_association" "evaluation" {
  network_interface_id      = azurerm_network_interface.evaluation.id
  network_security_group_id = azurerm_network_security_group.evaluation.id
}

resource "azurerm_linux_virtual_machine" "evaluation" {
  name                            = local.name
  resource_group_name             = azurerm_resource_group.evaluation.name
  location                        = azurerm_resource_group.evaluation.location
  size                            = "Standard_D2s_v5"
  admin_username                  = local.admin_username
  disable_password_authentication = true
  network_interface_ids           = [azurerm_network_interface.evaluation.id]
  secure_boot_enabled             = true
  vtpm_enabled                    = true

  admin_ssh_key {
    username   = local.admin_username
    public_key = trimspace(var.ssh_public_key)
  }

  os_disk {
    caching              = "ReadWrite"
    storage_account_type = "StandardSSD_LRS"
    disk_size_gb         = 64
  }

  source_image_reference {
    publisher = "Canonical"
    offer     = "ubuntu-24_04-lts"
    sku       = "server"
    version   = "latest"
  }

  custom_data = base64encode(<<-BOOTSTRAP
    #!/usr/bin/env bash
    set -euo pipefail
    umask 077
    scratch=$(mktemp -d)
    trap 'rm -rf -- "$scratch"' EXIT
    curl --fail --silent --show-error --proto '=https' --retry 4 --max-time 60 \
      '${var.bootstrap_url}' --output "$scratch/bootstrap.sh"
    printf '%s  %s\n' '${lower(var.bootstrap_sha256)}' "$scratch/bootstrap.sh" | sha256sum --check --strict
    bash "$scratch/bootstrap.sh"
  BOOTSTRAP
  )

  depends_on = [azurerm_network_interface_security_group_association.evaluation]
}

output "ssh_tunnel" {
  description = "Use the matching private key locally, then open http://127.0.0.1:7700."
  value       = "ssh -N -o ExitOnForwardFailure=yes -L 127.0.0.1:7700:127.0.0.1:7700 ${local.admin_username}@${azurerm_public_ip.evaluation.ip_address}"
}

output "bootstrap_status" {
  description = "Verify cloud-init completed before accessing the portal."
  value       = "ssh ${local.admin_username}@${azurerm_public_ip.evaluation.ip_address} sudo cloud-init status --wait --long"
}
