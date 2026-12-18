# Linux 2.4 GHz battery readings

The Device batteries widget combines UPower with direct HID queries for these
receiver variants. The agent needs read and write permissions on the matching
hidraw interface to send the status query and receive its reply. Keep the agent
unprivileged. Access to a composite receiver can also expose input events.

| Model | USB ID | Protocol reference |
| --- | --- | --- |
| VXE R1 (1 kHz) | 373b:1085 | [VXE Control](https://github.com/tunkyothedev/vxe-control) |
| AULA F75 | 3554:fa09 | [AULA F75](https://github.com/lukatasev/aula-f75) |
| GameSir Cyclone 2 (XInput) | 3537:100b | [Cyclone 2 Linux](https://github.com/vdemonchy/cyclone2-linux) |

The mouse and keyboard must be awake. Charging state is unavailable on the
keyboard. Receiver IDs can be shared across models, so names are inferred.
Bluetooth, wired connections and other controller modes use separate protocols.

To check hardware with permissions already configured, run from the repository root:

```sh
PHONEBOX_TEST_RECEIVERS=1 dotnet test agent/PhoneBox.Agent.Tests \
  --filter FullyQualifiedName=LinuxReceiverTests.ConnectedReceivers \
  --logger 'console;verbosity=detailed'
```

The test prints each detected battery and passes if at least one replies.
Check each expected name and compare the percentage with the manufacturer's app.
