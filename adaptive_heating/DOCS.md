# Adaptive Heating

Needs the [Adaptive Heating integration](https://github.com/0z00z0/ha-adaptive-heating). The [install steps](https://github.com/0z00z0/ha-adaptive-heating#install) cover both. The app has no options. Its settings are on the **Heating** page.

Set the heating label first, and every room is found on its own:

1. Install the integration and tick the heaters and sensors in its setup, which gives them the heating label. Labelling them manually in Home Assistant does the same.
2. Install this app and pick that same label on the **Settings → House** tab. With none picked, the app takes the integration's label by itself.
3. The rooms appear on their own.

[Issues](https://github.com/0z00z0/ha-adaptive-heating/issues) · MIT licence
