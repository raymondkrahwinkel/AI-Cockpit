# Strata

Select **Strata** in Manage profiles. The default uses the existing Windows scripts in `D:\AI\Strata`, model `qwen36` and loopback port 8080. Select `flash` to use the second script model. A session can also connect to the selected model on an already running local server. **Fetch running models** only reads the server.

The existing Windows startup script uses port 8080. To use a manual installation on another loopback port, start its server yourself and set that port on the profile. Closing the last Cockpit session stops a server started by the plugin.

Enable **Use Cockpit-managed Strata** to install Terminal and the engine into a separate per-user directory. **Check versions** reads the signed Strata feed. Use **Update** or enable automatic updates. An update requested during a session waits until all Strata sessions have closed. Strata's own startup update check is disabled.

Use **Load Strata catalog** to see the variants and hardware estimates reported by the installed version of Strata. The model download uses Strata's setup and leaves the server stopped. The GPU and hardware reserves apply on the host that runs Strata. Automatic GPU selection uses Strata's detected hardware. Profile settings can be edited before saving.
