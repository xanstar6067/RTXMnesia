using RTXMnesia.Dynamics;
using RTXMnesia.Hpl;
using RTXMnesia.ScriptApi;
using RTXMnesia.World;
using UnityEngine;

namespace RTXMnesia.Props
{
    /// <summary>
    /// cLuxProp_Item (LuxProp_Item.cpp): picked up on interaction into the inventory (<see cref="HplGame.AddItem"/>),
    /// "Picked up X" message, OnPickup callback. The flash when the player is near (outline effect) comes with the
    /// effect renderer.
    /// </summary>
    public sealed class PropItem : HplProp
    {
        string _itemType = "", _imageFile = "", _pickSound = "Generic", _subItemTypeName = "", _val = "", _extraVal = "";
        float _amount = 1f;

        public PropItem(AmnesiaEntity entity) : base(entity, HplEntityType.Prop) { }

        /// <summary>cLuxProp_Item::GetItemType: the inventory item type name.</summary>
        public string ItemType => _itemType;
        public bool ShowPickupGlow => _itemType is not ("Note" or "Diary");

        public string SubItemTypeName => _subItemTypeName;
        public string ImageFile => _imageFile;
        /// <summary>The journal text entry of a note or diary ("" for other items).</summary>
        public string NoteText => _val;
        public float Amount => _amount;

        /// <summary>cLuxProp_Item::mlSpawnContainerID: the broken object it came out of ("" for a placed item).</summary>
        public string SpawnContainer = "";

        protected override string DefaultFocusDistanceKey => "Item_DefaultMaxFocusDist";

        protected override void LoadVariables()
        {
            _itemType = HplGame.ItemType(SubType);
            _imageFile = VarString("ImageFile", "");
            _pickSound = VarString("PickSound", "Generic");
            _subItemTypeName = VarString("SubItemTypeName", "");
            switch (_itemType)
            {
                case "Coins": _amount = VarFloat("CoinAmount", 0f); break;
                case "Health":
                case "Sanity": _amount = VarFloat("HealAmount", 0f); break;
                case "LampOil": _amount = VarFloat("OilAmount", 0f); break;
            }
        }

        protected override void LoadInstanceVariables()
        {
            string custom = InstanceString("CustomSubItemTypeName", "");
            if (custom != "") _subItemTypeName = custom;
            if (_itemType == "Note")
            {
                _val = InstanceString("NoteText", "");
                _amount = InstanceBool("OpenNoteInJournal", true) ? 1f : -1f;
                _amount *= InstanceBool("UseNarration", false) ? 2f : 1f;
            }
            else if (_itemType == "Diary")
            {
                _val = InstanceString("DiaryText", "");
                _extraVal = InstanceString("DiaryCallback", "");
            }
        }

        public override bool CanInteract(HplPhysicsBody body) => !DestroyMe;

        public override bool OnInteract(HplPhysicsBody body, Vector3 hplFocusPos)
        {
            HplGame.AddItem(Map, Name, _itemType, _subItemTypeName, _imageFile, _amount, _val, _extraVal, out bool removeProp);
            if (removeProp)
            {
                Map.DestroyEntity(this);
                Map.sound.PlayGuiSoundData("ui/pick_" + _pickSound, RTXMnesia.Sound.SoundEntryType.World);
                if (HplGame.ShowPickUpMessage(_itemType))
                {
                    var hud = Map.hud;
                    hud.Messages.SetMessage(hud.Translate("Inventory", "PickedUp") + " " + hud.Translate("Inventory", "ItemName_" + _subItemTypeName), 0f);
                }
                RunCallbackFunc("OnPickup");
            }
            return true;
        }

        public override FocusCrosshair GetFocusCrosshair(HplPhysicsBody body, Vector3 hplFocusPos) => FocusCrosshair.Pick;

        float _flashAlpha;

        /// <summary>
        /// cLuxProp_Item::UpdatePropSpecific: within 4 m of the camera (on the ground plane) the item's flash fades in
        /// (1 per second), else out; while above 0 its meshes are flash objects of the effect renderer.
        /// </summary>
        protected override void UpdatePropSpecific(float timeStep)
        {
            if (!ShowPickupGlow || InteractionDisabled || Map.player == null || PhysicsBodies.Count == 0) return;
            Vector3 camera = Map.player.LogicCameraPosition, body = PhysicsBodies[0].Position;
            camera.y = 0f;
            body.y = 0f;
            if ((camera - body).sqrMagnitude < 4f * 4f) _flashAlpha = Mathf.Min(1f, _flashAlpha + timeStep);
            else _flashAlpha = Mathf.Max(0f, _flashAlpha - timeStep);
            if (_flashAlpha <= 0f || Map.effects == null) return;
            foreach (var r in Effects.HplEffectRenderer.MeshRenderers(GameObject.transform))
                Map.effects.Renderer.AddFlashObject(r, _flashAlpha);
        }
    }

    /// <summary>
    /// cLuxProp_LevelDoor (LuxProp_LevelDoor.cpp): a door to another map. Locked: the locked sound and text,
    /// at most every 2 s; else the map changes with the door's enter / exit sounds.
    /// </summary>
    public sealed class PropLevelDoor : HplProp
    {
        string _textEntry = "", _mapFile = "", _startPos = "", _lockedTextCat = "", _lockedTextEntry = "";
        string _enterSound = "", _exitSound = "";
        float _lockedCount;

        public bool Locked;
        public string LockedSound = "";
        bool _showStats = true;
        public string MapFile => _mapFile;
        /// <summary>The entry of the target's name in the "Levels" language category.</summary>
        public string TextEntry => _textEntry;

        public PropLevelDoor(AmnesiaEntity entity) : base(entity, HplEntityType.Prop) { }

        protected override string DefaultFocusDistanceKey => "LevelDoor_DefaultMaxFocusDist";

        protected override void LoadVariables()
        {
            _enterSound = VarString("EnterSound", "");
            _exitSound = VarString("ExitSound", "");
        }

        protected override void LoadInstanceVariables()
        {
            _textEntry = InstanceString("TextEntry", "");
            _mapFile = InstanceString("MapFile", "");
            _startPos = InstanceString("StartPos", "");
            Locked = InstanceBool("Locked", false);
            LockedSound = InstanceString("LockedSound", "");
            _lockedTextCat = InstanceString("LockedTextCat", "");
            _lockedTextEntry = InstanceString("LockedTextEntry", "");
            _showStats = InstanceBool("ShowStats", true);
        }

        public void SetLockedText(string cat, string entry)
        {
            _lockedTextCat = cat;
            _lockedTextEntry = entry;
        }

        public override bool CanInteract(HplPhysicsBody body) => true;

        public override bool OnInteract(HplPhysicsBody body, Vector3 hplFocusPos)
        {
            if (Locked)
            {
                if (_lockedCount <= 0f)
                {
                    Map.sound.PlayGuiSoundData(LockedSound, RTXMnesia.Sound.SoundEntryType.World);
                    if (_lockedTextCat != "" && _lockedTextEntry != "")
                        Map.hud.Messages.SetMessage(Map.hud.Translate(_lockedTextCat, _lockedTextEntry), 0f);
                    _lockedCount = 2f;
                }
            }
            else Map.ChangeMap(_mapFile, _startPos, _enterSound, _exitSound);
            return true;
        }

        protected override void UpdatePropSpecific(float timeStep)
        {
            if (_lockedCount > 0f) _lockedCount -= timeStep;
        }

        public override FocusCrosshair GetFocusCrosshair(HplPhysicsBody body, Vector3 hplFocusPos) => FocusCrosshair.LevelDoor;

        /// <summary>
        /// cLuxProp_LevelDoor::GetFocusText: the name of the map; with ShowStats the completion of the target map from
        /// its saved state ("N% Completed", 0 % before the first visit). Commented out by Frictional, shown here
        /// with the completion counter (<see cref="RTXMnesia.Ui.HplCompletionCount.ShowCounter"/>).
        /// </summary>
        public override string GetFocusText()
        {
            string text = Map.hud.Translate("Levels", _textEntry) + "\n";
            if (!_showStats || !RTXMnesia.Ui.HplCompletionCount.ShowCounter) return text;
            int percent = 0;
            var saved = HplSavedMaps.Get(HplMapChange.FileToMapName(_mapFile));
            if (saved != null && saved.totalCompletionAmount > 0)
                percent = (int)((float)saved.currentCompletionAmount / saved.totalCompletionAmount * 100f);
            return text + percent + "% " + Map.hud.Translate("CompletionCount", "Completed");
        }
    }
}
