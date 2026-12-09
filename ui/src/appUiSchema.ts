// The settings form on the System page. The "Settings" card around it, with the Save and Reset buttons,
// is drawn by SystemConfig.tsx, so this layout has no Group of its own.
const appUiSchema = {
    type: "VerticalLayout",
    elements: [
        { type: "Control", scope: "#/properties/OpenAiApiKey" },
        { type: "Control", scope: "#/properties/FirecrawlApiKey" },
        { type: "Control", scope: "#/properties/OpenAiModel" },
        { type: "Control", scope: "#/properties/PowerOpenAiModel" },
        { type: "Control", scope: "#/properties/ConversationInactivityTimeoutSeconds" },
        { type: "Control", scope: "#/properties/MemoryServiceMaxMemories" },
        { type: "Control", scope: "#/properties/PlaybackVolume" },
        { type: "Control", scope: "#/properties/S330Enabled" },
        { type: "Control", scope: "#/properties/RayBitEnabled" },
        { type: "Control", scope: "#/properties/NightModeEnabled" },
        { type: "Control", scope: "#/properties/NightModeIdleTimeoutMinutes" },
    ]
  };

export default appUiSchema;
