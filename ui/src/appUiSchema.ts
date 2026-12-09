const appUiSchema = {
    type: "VerticalLayout",
    elements: [
        {
            type: "Group",
            label: "Settings",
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
      }
    ]
  };

export default appUiSchema;
