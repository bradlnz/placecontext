# Evaluate PlaceContext on a cloud VM

These templates create an Ubuntu VM, an encrypted disk, a public IPv4 address
and a network that allows SSH from one address you specify. The VM runs the
version-pinned PlaceContext evaluation installer with Docker, k3d and bundled
PostgreSQL. The portal and database are **not exposed publicly**.

**Evaluation only.** This is a single host, not a production cluster or managed
database service. Use synthetic data. The VM, disk and IPv4 address may incur
charges until you remove them. If you need separate workers, managed
PostgreSQL, external storage and TLS, start with the
[production Kubernetes guide](../release/README.md#production-on-kubernetes).

## AWS: CloudFormation

1. Download [aws.yaml](aws.yaml) and open the
   [CloudFormation console](https://console.aws.amazon.com/cloudformation/).
2. In your chosen region, create a stack with **Upload a template file**.
   Select an existing EC2 key pair and supply your public IPv4 address with
   `/32` as `SshCidr`. Review the resources and costs before creating the stack.
3. Use **BootstrapStatus** in the stack outputs to wait for cloud-init to
   finish. Then run **SshTunnel** with your matching SSH key and open
   [localhost:7700](http://127.0.0.1:7700).

A CloudFormation **Quick Create** button can prefill this wizard after a
maintainer hosts the template in an authorised S3 bucket. AWS does not accept
a GitHub raw URL for Quick Create. See
[AWS Quick Create links](https://docs.aws.amazon.com/AWSCloudFormation/latest/UserGuide/cfn-console-create-stacks-quick-create-links.html).
Delete the stack after evaluating.

## Azure: Terraform

With Azure CLI authentication, [Terraform](https://developer.hashicorp.com/terraform/install)
and an active subscription, open [azure/](azure/) from a checkout of this
repository. Supply `subscription_id`, `location`, an unused
`resource_group_suffix`, one IPv4 address as `ssh_source_cidr` with `/32`,
and your RSA **public** key as `ssh_public_key`.

Run `terraform init`, review `terraform plan`, and run `terraform apply` only
if you approve the resources. Use the `bootstrap_status` and `ssh_tunnel`
outputs in that order, then open [localhost:7700](http://127.0.0.1:7700).
An Azure Portal **Deploy to Azure** button requires an ARM template; this
Terraform path does not use ARM. Run `terraform destroy` after evaluating.

## Google Cloud: Infrastructure Manager or Terraform

Use [gcp/](gcp/) in a billing-enabled project with the Compute Engine API
enabled. Supply `project_id`, `zone`, your public IPv4 address as
`ssh_client_cidr` with `/32`, and your SSH **public** key as `ssh_public_key`.

In [Google Cloud Infrastructure Manager](https://console.cloud.google.com/infra-manager/deployments),
create a deployment from the public Git repository, select the
`deploy/evaluation/gcp` directory and a reviewed revision, and provide the
inputs. Preview changes before approving deployment. The deployment service
account must have permissions to create the Compute Engine and network
resources; the VM itself does not need a service account. Alternatively, run
`terraform init`, `terraform plan` and `terraform apply` from that directory.
See [Google's deployment guide](https://docs.cloud.google.com/infrastructure-manager/docs/deploy-resources).

Once bootstrap is complete, use the `ssh_tunnel` output, then open
[localhost:7700](http://127.0.0.1:7700). Check startup progress over SSH with
`sudo journalctl -u google-startup-scripts.service`. Delete the deployment and
its resources with Infrastructure Manager, or run `terraform destroy` if you
used the CLI. Organisations that require OS Login or forbid public VM
addresses need to adapt the template.

## Check an installation

Wait until the provider bootstrap logs show the local health check passed, then
open the SSH tunnel. Do not open port 7700 on the public firewall. If the VM is
created but bootstrap fails, inspect the startup logs rather than treating
infrastructure creation as application readiness.
