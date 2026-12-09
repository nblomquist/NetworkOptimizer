# Monitor an OpenWrt modem with ModemManager

Choose **Settings → Cellular Modem → ModemManager / mmcli (SSH)** to poll a router running ModemManager. Network Optimizer connects over Secure Shell (SSH) and runs the router's existing `mmcli` command. The Docker container needs network access to the router. The router needs working machine-readable output from `mmcli -L -J`.

1. Edit the existing modem entry or add one. Enter the router host, SSH username, and password or site-managed SSH key.
2. Leave the selector empty for a single modem. If the router has multiple modems, enter the exact primary port (such as `cdc-wdm0`) or physical USB bus (such as `1-1.2`) reported by ModemManager. The numbered modem object is rediscovered each poll.
3. Save the modem and select **Refresh**. Check **Last Polled** and the cellular dashboard card for the modem state, carrier, reported signal quality, and available radio measurements.

When extended signal reporting is unavailable, basic status still works. The live card labels the modem's quality estimate as recent, cached, or age unknown. Only a recent estimate enters the signal-quality chart or alert evaluator. Radio readings are observed at poll time. The provider never enables periodic reporting or opens a modem port.

## Fork image

This branch builds the application as `2.12.0+nb.1`. After review, pushing the Git tag `nb-image-2.12.0-nb.1` at the approved commit triggers the fork's **Publish reviewed fork image** workflow. GitHub Actions must be enabled for the fork. Branch pushes do not trigger publication.

Once that workflow succeeds, set the existing Compose service's image to `ghcr.io/nblomquist/network-optimizer:2.12.0-nb.1`, pull it, and recreate that service with its existing data volume and environment. Pulling a private package requires registry credentials with read access. To switch back, restore the previous image reference and recreate the same service.
