ControllerHandFallback.cs and PalmBlastInput.cs were written by Arfin Ifthekhar (team member) and come from
https://github.com/Arfin-Ifthekhar/vr-ai-director-builds/tree/main/plugins/FirstHand
They make controllers drive the hands when optical hand tracking is not available (Quest Link in a built .exe),
and add the Palm Blast gesture on the A / X button. Copied here so a build from this project has working hands.
ControllerHandFallback.cs was modified locally to read the controller pose via OVRInput (tracking space), the same source as OVRCameraRig.
