using System.Collections.Generic;

namespace Decompiler
{
    internal class NativeTypeOverride
    {
        private readonly string Name;
        private readonly int Index;
        private readonly Types.TypeInfo NewType;
        private static readonly Dictionary<string, List<NativeTypeOverride>> OverridesByName = new(System.StringComparer.Ordinal);
        private static bool initialized;

        private NativeTypeOverride(string name, int index, Types.TypeInfo newType)
        {
            Name = name;
            Index = index;
            NewType = newType;
        }

        private static void Add(string name, int index, Types.TypeInfo newType)
        {
            if (!OverridesByName.TryGetValue(name, out var list))
            {
                list = new List<NativeTypeOverride>(2);
                OverridesByName[name] = list;
            }
            list.Add(new NativeTypeOverride(name, index, newType));
        }

        public static void Initialize()
        {
            if (initialized) return;
            initialized = true;
            // PAD control type

            Add("IS_CONTROL_ENABLED", 0, Types.ECONTROLTYPE);
            Add("IS_CONTROL_PRESSED", 0, Types.ECONTROLTYPE);
            Add("IS_CONTROL_RELEASED", 0, Types.ECONTROLTYPE);
            Add("IS_CONTROL_JUST_PRESSED", 0, Types.ECONTROLTYPE);
            Add("IS_CONTROL_JUST_RELEASED", 0, Types.ECONTROLTYPE);
            Add("GET_CONTROL_VALUE", 0, Types.ECONTROLTYPE);
            Add("GET_CONTROL_NORMAL", 0, Types.ECONTROLTYPE);
            Add("GET_CONTROL_UNBOUND_NORMAL", 0, Types.ECONTROLTYPE);
            Add("SET_CONTROL_VALUE_NEXT_FRAME", 0, Types.ECONTROLTYPE);
            Add("IS_DISABLED_CONTROL_PRESSED", 0, Types.ECONTROLTYPE);
            Add("IS_DISABLED_CONTROL_RELEASED", 0, Types.ECONTROLTYPE);
            Add("IS_DISABLED_CONTROL_JUST_PRESSED", 0, Types.ECONTROLTYPE);
            Add("IS_DISABLED_CONTROL_JUST_RELEASED", 0, Types.ECONTROLTYPE);
            Add("GET_DISABLED_CONTROL_NORMAL", 0, Types.ECONTROLTYPE);
            Add("GET_DISABLED_CONTROL_UNBOUND_NORMAL", 0, Types.ECONTROLTYPE);
            Add("GET_CONTROL_HOW_LONG_AGO", 0, Types.ECONTROLTYPE);
            Add("IS_USING_KEYBOARD_AND_MOUSE", 0, Types.ECONTROLTYPE);
            Add("IS_USING_CURSOR", 0, Types.ECONTROLTYPE);
            Add("IS_USING_REMOTE_PLAY", 0, Types.ECONTROLTYPE);
            Add("HAVE_CONTROLS_CHANGED", 0, Types.ECONTROLTYPE);
            Add("GET_CONTROL_INSTRUCTIONAL_BUTTONS_STRING", 0, Types.ECONTROLTYPE);
            Add("GET_CONTROL_GROUP_INSTRUCTIONAL_BUTTONS_STRING", 0, Types.ECONTROLTYPE);
            Add("SET_CONTROL_LIGHT_EFFECT_COLOR", 0, Types.ECONTROLTYPE);
            Add("CLEAR_CONTROL_LIGHT_EFFECT", 0, Types.ECONTROLTYPE);
            Add("SET_CONTROL_SHAKE", 0, Types.ECONTROLTYPE);
            Add("SET_CONTROL_TRIGGER_SHAKE", 0, Types.ECONTROLTYPE);
            Add("STOP_CONTROL_SHAKE", 0, Types.ECONTROLTYPE);
            Add("SET_CONTROL_SHAKE_SUPPRESSED_ID", 0, Types.ECONTROLTYPE);
            Add("CLEAR_CONTROL_SHAKE_SUPPRESSED_ID", 0, Types.ECONTROLTYPE);
            Add("SET_INPUT_EXCLUSIVE", 0, Types.ECONTROLTYPE);
            Add("DISABLE_CONTROL_ACTION", 0, Types.ECONTROLTYPE);
            Add("ENABLE_CONTROL_ACTION", 0, Types.ECONTROLTYPE);
            Add("DISABLE_ALL_CONTROL_ACTIONS", 0, Types.ECONTROLTYPE);
            Add("ENABLE_ALL_CONTROL_ACTIONS", 0, Types.ECONTROLTYPE);
            Add("ALLOW_ALTERNATIVE_SCRIPT_CONTROLS_LAYOUT", 0, Types.ECONTROLTYPE);

            // PAD control action

            Add("IS_CONTROL_ENABLED", 1, Types.ECONTROLACTION);
            Add("IS_CONTROL_PRESSED", 1, Types.ECONTROLACTION);
            Add("IS_CONTROL_RELEASED", 1, Types.ECONTROLACTION);
            Add("IS_CONTROL_JUST_PRESSED", 1, Types.ECONTROLACTION);
            Add("IS_CONTROL_JUST_RELEASED", 1, Types.ECONTROLACTION);
            Add("GET_CONTROL_VALUE", 1, Types.ECONTROLACTION);
            Add("GET_CONTROL_NORMAL", 1, Types.ECONTROLACTION);
            Add("GET_CONTROL_UNBOUND_NORMAL", 1, Types.ECONTROLACTION);
            Add("SET_CONTROL_VALUE_NEXT_FRAME", 1, Types.ECONTROLACTION);
            Add("IS_DISABLED_CONTROL_PRESSED", 1, Types.ECONTROLACTION);
            Add("IS_DISABLED_CONTROL_RELEASED", 1, Types.ECONTROLACTION);
            Add("IS_DISABLED_CONTROL_JUST_PRESSED", 1, Types.ECONTROLACTION);
            Add("IS_DISABLED_CONTROL_JUST_RELEASED", 1, Types.ECONTROLACTION);
            Add("GET_DISABLED_CONTROL_NORMAL", 1, Types.ECONTROLACTION);
            Add("GET_DISABLED_CONTROL_UNBOUND_NORMAL", 1, Types.ECONTROLACTION);
            Add("GET_CONTROL_INSTRUCTIONAL_BUTTONS_STRING", 1, Types.ECONTROLACTION);
            Add("SET_INPUT_EXCLUSIVE", 1, Types.ECONTROLACTION);
            Add("DISABLE_CONTROL_ACTION", 1, Types.ECONTROLACTION);
            Add("ENABLE_CONTROL_ACTION", 1, Types.ECONTROLACTION);

            // HUD, GRAPHICS hud component

            Add("IS_HUD_COMPONENT_ACTIVE", 0, Types.EHUDCOMPONENT);
            Add("IS_SCRIPTED_HUD_COMPONENT_ACTIVE", 0, Types.EHUDCOMPONENT);
            Add("HIDE_SCRIPTED_HUD_COMPONENT_THIS_FRAME", 0, Types.EHUDCOMPONENT);
            Add("SHOW_SCRIPTED_HUD_COMPONENT_THIS_FRAME", 0, Types.EHUDCOMPONENT);
            Add("IS_SCRIPTED_HUD_COMPONENT_HIDDEN_THIS_FRAME", 0, Types.EHUDCOMPONENT);
            Add("HIDE_HUD_COMPONENT_THIS_FRAME", 0, Types.EHUDCOMPONENT);
            Add("SHOW_HUD_COMPONENT_THIS_FRAME", 0, Types.EHUDCOMPONENT);
            Add("RESET_HUD_COMPONENT_VALUES", 0, Types.EHUDCOMPONENT);
            Add("SET_HUD_COMPONENT_POSITION", 0, Types.EHUDCOMPONENT);
            Add("GET_HUD_COMPONENT_POSITION", 0, Types.EHUDCOMPONENT);
            Add("REQUEST_SCALEFORM_SCRIPT_HUD_MOVIE", 0, Types.EHUDCOMPONENT);
            Add("HAS_SCALEFORM_SCRIPT_HUD_MOVIE_LOADED", 0, Types.EHUDCOMPONENT);
            Add("REMOVE_SCALEFORM_SCRIPT_HUD_MOVIE", 0, Types.EHUDCOMPONENT);

            // PED ped type

            Add("CREATE_PED", 0, Types.EPEDTYPE);
            Add("CREATE_PED_INSIDE_VEHICLE", 1, Types.EPEDTYPE);

            // PED ped component type

            Add("GET_PED_DRAWABLE_VARIATION", 1, Types.EPEDCOMPONENTTYPE);
            Add("GET_NUMBER_OF_PED_DRAWABLE_VARIATIONS", 1, Types.EPEDCOMPONENTTYPE);
            Add("GET_PED_TEXTURE_VARIATION", 1, Types.EPEDCOMPONENTTYPE);
            Add("GET_NUMBER_OF_PED_TEXTURE_VARIATIONS", 1, Types.EPEDCOMPONENTTYPE);
            Add("GET_PED_PALETTE_VARIATION", 1, Types.EPEDCOMPONENTTYPE);
            Add("IS_PED_COMPONENT_VARIATION_VALID", 1, Types.EPEDCOMPONENTTYPE);
            Add("SET_PED_PRELOAD_VARIATION_DATA", 1, Types.EPEDCOMPONENTTYPE);
            Add("SET_PED_PRELOAD_PROP_DATA", 1, Types.EPEDCOMPONENTTYPE);
            Add("GET_PED_PROP_INDEX", 1, Types.EPEDCOMPONENTTYPE);
            Add("GET_PED_PROP_TEXTURE_INDEX", 1, Types.EPEDCOMPONENTTYPE);
            Add("SET_PED_COMPONENT_VARIATION", 1, Types.EPEDCOMPONENTTYPE);

            // SYSTEM, MISC stack size

            Add("START_NEW_SCRIPT", 1, Types.ESTACKSIZE);
            Add("START_NEW_SCRIPT_WITH_ARGS", 3, Types.ESTACKSIZE);
            Add("START_NEW_SCRIPT_WITH_NAME_HASH", 1, Types.ESTACKSIZE);
            Add("START_NEW_SCRIPT_WITH_NAME_HASH_AND_ARGS", 3, Types.ESTACKSIZE);
            Add("GET_NUMBER_OF_FREE_STACKS_OF_THIS_SIZE", 0, Types.ESTACKSIZE);

            // DECORATOR decorator type

            Add("DECOR_REGISTER", 1, Types.EDECORATORTYPE);
            Add("DECOR_IS_REGISTERED_AS_TYPE", 1, Types.EDECORATORTYPE);

            // SCRIPT event group

            Add("GET_NUMBER_OF_EVENTS", 0, Types.EEVENTGROUP);
            Add("GET_EVENT_EXISTS", 0, Types.EEVENTGROUP);
            Add("GET_EVENT_AT_INDEX", 0, Types.EEVENTGROUP);
            Add("GET_EVENT_DATA", 0, Types.EEVENTGROUP);
            Add("TRIGGER_SCRIPT_EVENT", 0, Types.EEVENTGROUP);
            Add("SEND_TU_SCRIPT_EVENT", 0, Types.EEVENTGROUP);

            // HUD hud colour

            Add("GET_HUD_COLOUR", 0, Types.EHUDCOLOUR);
            Add("REPLACE_HUD_COLOUR", 0, Types.EHUDCOLOUR);
            Add("REPLACE_HUD_COLOUR", 1, Types.EHUDCOLOUR);
            Add("REPLACE_HUD_COLOUR_WITH_RGBA", 0, Types.EHUDCOLOUR);
            Add("SET_CUSTOM_MP_HUD_COLOR", 0, Types.EHUDCOLOUR);
            Add("SET_COLOUR_OF_NEXT_TEXT_COMPONENT", 0, Types.EHUDCOLOUR);

            // HUD blip sprites

            Add("GET_NEXT_BLIP_INFO_ID", 0, Types.EBLIPSPRITE);
            Add("GET_FIRST_BLIP_INFO_ID", 0, Types.EBLIPSPRITE);
            Add("GET_CLOSEST_BLIP_INFO_ID", 0, Types.EBLIPSPRITE);
            Add("SET_BLIP_SPRITE", 1, Types.EBLIPSPRITE);
            Add("GET_BLIP_SPRITE", -1, Types.EBLIPSPRITE);
            Add("CUSTOM_MINIMAP_SET_BLIP_OBJECT", 0, Types.EBLIPSPRITE);

            // PED knockoff vehicle

            Add("SET_PED_CAN_BE_KNOCKED_OFF_VEHICLE", 1, Types.EKNOCKOFFVEHICLE);

            // PED combat movement

            Add("SET_PED_COMBAT_MOVEMENT", 1, Types.ECOMBATMOVEMENT);

            // PED combat attribute

            Add("SET_PED_COMBAT_ATTRIBUTES", 1, Types.ECOMBATATTRIBUTE);

            // MISC dispatch type

            Add("ENABLE_DISPATCH_SERVICE", 0, Types.EDISPATCHTYPE);
            Add("BLOCK_DISPATCH_SERVICE_RESOURCE_CREATION", 0, Types.EDISPATCHTYPE);
            Add("GET_NUMBER_RESOURCES_ALLOCATED_TO_WANTED_LEVEL", 0, Types.EDISPATCHTYPE);
            Add("CREATE_INCIDENT", 0, Types.EDISPATCHTYPE);
            Add("CREATE_INCIDENT_WITH_ENTITY", 0, Types.EDISPATCHTYPE);
            Add("SET_INCIDENT_REQUESTED_UNITS", 1, Types.EDISPATCHTYPE);

            // MISC level index

            Add("GET_INDEX_OF_CURRENT_LEVEL", -1, Types.ELEVELINDEX);

            // CAM view mode context

            Add("GET_CAM_ACTIVE_VIEW_MODE_CONTEXT", -1, Types.EVIEWMODECONTEXT);
            Add("GET_CAM_VIEW_MODE_FOR_CONTEXT", 0, Types.EVIEWMODECONTEXT);
            Add("SET_CAM_VIEW_MODE_FOR_CONTEXT", 0, Types.EVIEWMODECONTEXT);

            // SYSTEM thread priority

            Add("SET_THIS_THREAD_PRIORITY", 0, Types.ETHREADPRIORITY);

            // PLAYER set player control flags

            Add("SET_PLAYER_CONTROL", 2, Types.ESETPLAYERCONTROLFLAGS);

            // TASK script lookat flags

            Add("TASK_LOOK_AT_COORD", 5, Types.ESCRIPTLOOKATFLAGS);
            Add("TASK_LOOK_AT_ENTITY", 3, Types.ESCRIPTLOOKATFLAGS);

            // TASK script task hash

            Add("GET_SCRIPT_TASK_STATUS", 1, Types.ESCRIPTTASKHASH);

            // EVENT, SCRIPT event type

            Add("CLEAR_DECISION_MAKER_EVENT_RESPONSE", 1, Types.EEVENTTYPE);
            Add("BLOCK_DECISION_MAKER_EVENT", 1, Types.EEVENTTYPE);
            Add("UNBLOCK_DECISION_MAKER_EVENT", 1, Types.EEVENTTYPE);
            Add("ADD_SHOCKING_EVENT_AT_POSITION", 0, Types.EEVENTTYPE);
            Add("ADD_SHOCKING_EVENT_FOR_ENTITY", 0, Types.EEVENTTYPE);
            Add("IS_SHOCKING_EVENT_IN_SPHERE", 0, Types.EEVENTTYPE);
            Add("SUPPRESS_SHOCKING_EVENT_TYPE_NEXT_FRAME", 0, Types.EEVENTTYPE);
            Add("GET_EVENT_AT_INDEX", -1, Types.EEVENTTYPE);

            // CAM view mode

            Add("GET_FOLLOW_PED_CAM_VIEW_MODE", -1, Types.EVIEWMODE);
            Add("SET_FOLLOW_PED_CAM_VIEW_MODE", 0, Types.EVIEWMODE);
            Add("GET_FOLLOW_VEHICLE_CAM_VIEW_MODE", -1, Types.EVIEWMODE);
            Add("SET_FOLLOW_VEHICLE_CAM_VIEW_MODE", 0, Types.EVIEWMODE);
            Add("GET_CAM_VIEW_MODE_FOR_CONTEXT", -1, Types.EVIEWMODE);
            Add("SET_CAM_VIEW_MODE_FOR_CONTEXT", 1, Types.EVIEWMODE);
        }

        public static void Visit(ref NativeDBEntry entry)
        {
            if (entry.name == null || !OverridesByName.TryGetValue(entry.name, out var list))
                return;
            foreach (var ovr in list)
            {
                if (ovr.Index == -1)
                    entry.SetReturnType(ovr.NewType);
                else
                    entry.SetParamType(ovr.Index, ovr.NewType);
            }
        }
    }
}
