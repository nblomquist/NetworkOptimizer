# Monitor an OpenWrt modem with ModemManager

Choose **Settings → Cellular Modem → ModemManager / mmcli (SSH)** to poll a router running ModemManager. Network Optimizer connects over Secure Shell (SSH) and runs the router's existing `mmcli` command. The Docker container needs network access to the router. The router needs working machine-readable output from `mmcli -L -J`.

1. Edit the existing modem entry or add one. Enter the router host, SSH username, and password or site-managed SSH key.
2. Leave the selector empty for a single modem. If the router has multiple modems, enter the exact primary port (such as `cdc-wdm0`) or physical USB bus (such as `1-1.2`) reported by ModemManager. The numbered modem object is rediscovered each poll.
3. Save the modem and select **Refresh**. Check **Last Polled** and the cellular dashboard card for the modem state, carrier, reported signal quality, and available radio measurements.

## Enable detailed radio readings

If the dashboard says **Extended radio readings are unavailable**, check ModemManager on the OpenWrt router. Run `mmcli -L` to find the modem number, then use that number in place of `0` below.

```sh
mmcli -m 0 --signal-get
```

If this shows `refresh rate: 0 seconds` and no radio readings, enable periodic sampling. A 30-second interval worked on the GL-XE3000 with a Quectel RM520N-GL. You can choose a different interval in seconds.

```sh
mmcli -m 0 --signal-setup=30
sleep 35
mmcli -m 0 --signal-get
```

Once the output shows measurements under a radio heading such as `5G`, select **Refresh** on the **Cellular Stats** dashboard card. ModemManager collects samples on its own timer. Each Network Optimizer refresh reads the latest sample with `--signal-get`. Set the interval once per modem session. On ModemManager 1.24.0, repeating `--signal-setup=30` on an enabled modem restarts the timer and requests another sample, even when the interval is already 30 seconds.

After a router reboot or ModemManager restart, check the modem number and refresh rate again. Reapply the setting if the rate has returned to zero. To turn periodic sampling off, run `mmcli -m 0 --signal-setup=0` with the current modem number.

Basic status works even when extended readings are unavailable. The percentage on the card is a separate estimate. ModemManager marks it as recent, cached, or age unknown. Only a recent estimate enters the signal-quality chart or alert evaluator.

## Fork image

This branch builds the application as `2.12.0+nb.1`. After review, pushing the Git tag `nb-image-2.12.0-nb.1` at the approved commit triggers the fork's **Publish reviewed fork image** workflow. GitHub Actions must be enabled for the fork. Branch pushes do not trigger publication.

Once that workflow succeeds, set the existing Compose service's image to `ghcr.io/nblomquist/network-optimizer:2.12.0-nb.1`, pull it, and recreate that service with its existing data volume and environment. Pulling a private package requires registry credentials with read access. To switch back, restore the previous image reference and recreate the same service.
