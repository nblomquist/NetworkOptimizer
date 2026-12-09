# Monitor an OpenWrt modem with ModemManager

Choose **Settings → Cellular Modem → ModemManager / mmcli (SSH)** to poll a router running ModemManager. Network Optimizer connects over Secure Shell (SSH) and runs the router's existing `mmcli` command. The Docker container needs network access to the router. The router needs working machine-readable output from `mmcli -L -J`.

1. Edit the existing modem entry or add one. Enter the router host, SSH username, and password or site-managed SSH key.
2. Leave the selector empty for a single modem. If the router has multiple modems, enter the exact primary port (such as `cdc-wdm0`) or physical USB bus (such as `1-1.2`) reported by ModemManager. The numbered modem object is rediscovered each poll.
3. Save the modem and select **Refresh**. Check **Last Polled** and the cellular dashboard card for the modem state, carrier, reported signal quality, and available radio measurements.

## Enable detailed radio readings

### Keep 30-second sampling enabled after reboot

Save the interval on the OpenWrt router. In the OpenWrt web interface, go to **Network → Interfaces**, edit the interface that uses the **ModemManager** protocol, set **General Settings → Signal Refresh Rate** to `30` seconds, then save and apply. OpenWrt applies that value whenever it brings the cellular interface up, including after a reboot. Network Optimizer reads the samples on its regular polls.

If sampling is already running and you want to save the setting without cycling the connection, use the router shell. This command shows which interface uses ModemManager.

```sh
uci show network | grep "\\.proto='modemmanager'$"
```

For `network.cellular.proto='modemmanager'`, run the following commands. Substitute the interface name from your output if it differs.

```sh
uci set network.cellular.signalrate='30'
uci commit network
uci get network.cellular.signalrate
```

The last command should print `30`. These commands save the setting for the next interface startup. If 30-second sampling is already active, setup is complete. To start sampling immediately on a modem that currently reports zero, use the commands below. [OpenWrt 25.12 interface setup](https://github.com/openwrt/packages/blob/openwrt-25.12/net/modemmanager/files/lib/netifd/proto/modemmanager.sh#L742-L748)

### Verify the running modem

Run `mmcli -L` on the router to find the modem number, then use that number in place of `0` below.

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

To turn periodic sampling off, save a **Signal Refresh Rate** of `0` for the interface. To stop it in the current session as well, run `mmcli -m 0 --signal-setup=0` with the current modem number.

Basic status works even when extended readings are unavailable. The percentage on the card is a separate estimate. ModemManager marks it as recent, cached, or age unknown. Only a recent estimate enters the signal-quality chart or alert evaluator.

## Fork image

This branch builds the application as `2.12.0+nb.1`. After review, pushing the Git tag `nb-image-2.12.0-nb.1` at the approved commit triggers the fork's **Publish reviewed fork image** workflow. GitHub Actions must be enabled for the fork. Branch pushes do not trigger publication.

Once that workflow succeeds, set the existing Compose service's image to `ghcr.io/nblomquist/network-optimizer:2.12.0-nb.1`, pull it, and recreate that service with its existing data volume and environment. Pulling a private package requires registry credentials with read access. To switch back, restore the previous image reference and recreate the same service.
