using System;
using System.Collections;
using UnityEngine.EventSystems;

namespace UnityEngine.UI
{
    /// A value between minValue and maxValue, shown by a fill rect and a handle and set by
    /// dragging, clicking the track or the arrow keys.
    public partial class Slider
    {
        public enum Axis { Horizontal = 0, Vertical = 1 }

        [NonSerialized] Image m_FillImage;
        [NonSerialized] RectTransform m_FillContainerRect;
        [NonSerialized] RectTransform m_HandleContainerRect;
        [NonSerialized] Vector2 grab;
        DrivenRectTransformTracker m_Tracker;

        protected Slider()
        {
            m_Direction = Direction.LeftToRight;
            m_MinValue = 0f;
            m_MaxValue = 1f;
            m_OnValueChanged = new SliderEvent();
        }

        public RectTransform fillRect
        {
            get => m_FillRect;
            set { if (m_FillRect == value) return; m_FillRect = value; UpdateCachedReferences(); UpdateVisuals(); }
        }

        public RectTransform handleRect
        {
            get => m_HandleRect;
            set { if (m_HandleRect == value) return; m_HandleRect = value; UpdateCachedReferences(); UpdateVisuals(); }
        }

        public Direction direction
        {
            get => m_Direction;
            set { if (m_Direction == value) return; m_Direction = value; UpdateVisuals(); }
        }

        public float minValue
        {
            get => m_MinValue;
            set { if (m_MinValue == value) return; m_MinValue = value; Set(m_Value); UpdateVisuals(); }
        }

        public float maxValue
        {
            get => m_MaxValue;
            set { if (m_MaxValue == value) return; m_MaxValue = value; Set(m_Value); UpdateVisuals(); }
        }

        public bool wholeNumbers
        {
            get => m_WholeNumbers;
            set { if (m_WholeNumbers == value) return; m_WholeNumbers = value; Set(m_Value); UpdateVisuals(); }
        }

        public virtual float value
        {
            get => wholeNumbers ? Mathf.Round(m_Value) : m_Value;
            set => Set(value);
        }

        public virtual void SetValueWithoutNotify(float input) => Set(input, false);

        /// The value as a fraction of the range (0 when the range is empty).
        public float normalizedValue
        {
            get => Mathf.Approximately(minValue, maxValue) ? 0f : Mathf.InverseLerp(minValue, maxValue, value);
            set => this.value = Mathf.Lerp(minValue, maxValue, value);
        }

        public SliderEvent onValueChanged
        {
            get => m_OnValueChanged;
            set => m_OnValueChanged = value;
        }

        /// One arrow-key step: 1 for whole numbers, else a tenth of the range.
        float stepSize => wholeNumbers ? 1f : (maxValue - minValue) * 0.1f;

        public virtual void Rebuild(CanvasUpdate executing) { }
        public virtual void LayoutComplete() { }
        public virtual void GraphicUpdateComplete() { }

        protected override void OnEnable()
        {
            base.OnEnable();
            UpdateCachedReferences();
            Set(m_Value, false);
            UpdateVisuals();
        }

        protected override void OnDisable()
        {
            m_Tracker.Clear();
            base.OnDisable();
        }

        /// An animated fill or handle drives the value.
        protected override void OnDidApplyAnimationProperties()
        {
            m_Value = Clamped(m_Value);
            float before = normalizedValue;
            int a = (int)axis;
            if (m_FillContainerRect != null)
            {
                if (m_FillImage != null && m_FillImage.type == Image.Type.Filled) before = m_FillImage.fillAmount;
                else before = reverseValue ? 1f - m_FillRect.anchorMin[a] : m_FillRect.anchorMax[a];
            }
            else if (m_HandleContainerRect != null) before = reverseValue ? 1f - m_HandleRect.anchorMin[a] : m_HandleRect.anchorMin[a];
            UpdateVisuals();
            if (before != normalizedValue)
            {
                UISystemProfilerApi.AddMarker("Slider.value", this);
                onValueChanged.Invoke(m_Value);
            }
            base.OnDidApplyAnimationProperties();
        }

        /// The fill and handle are used only when they are not the slider itself; their parents are
        /// the tracks.
        void UpdateCachedReferences()
        {
            if (m_FillRect != null && m_FillRect != (RectTransform)transform)
            {
                m_FillImage = m_FillRect.GetComponent<Image>();
                m_FillContainerRect = m_FillRect.parent != null ? m_FillRect.parent.GetComponent<RectTransform>() : null;
            }
            else
            {
                m_FillRect = null;
                m_FillContainerRect = null;
                m_FillImage = null;
            }
            if (m_HandleRect != null && m_HandleRect != (RectTransform)transform)
                m_HandleContainerRect = m_HandleRect.parent != null ? m_HandleRect.parent.GetComponent<RectTransform>() : null;
            else
            {
                m_HandleRect = null;
                m_HandleContainerRect = null;
            }
        }

        float Clamped(float input)
        {
            float v = Mathf.Clamp(input, minValue, maxValue);
            return wholeNumbers ? Mathf.Round(v) : v;
        }

        /// Sets the value (clamped, rounded for whole numbers); the event fires when it changed.
        protected virtual void Set(float input, bool sendCallback = true)
        {
            float v = Clamped(input);
            if (m_Value == v) return;
            m_Value = v;
            UpdateVisuals();
            if (!sendCallback) return;
            UISystemProfilerApi.AddMarker("Slider.value", this);
            m_OnValueChanged.Invoke(v);
        }

        protected override void OnRectTransformDimensionsChange()
        {
            base.OnRectTransformDimensionsChange();
            if (!IsActive()) return;
            UpdateVisuals();
        }

        Axis axis => m_Direction == Direction.LeftToRight || m_Direction == Direction.RightToLeft ? Axis.Horizontal : Axis.Vertical;

        bool reverseValue => m_Direction == Direction.RightToLeft || m_Direction == Direction.TopToBottom;

        /// The fill spans the track from its start to the value (a Filled image's fillAmount
        /// instead); the handle sits at the value.
        void UpdateVisuals()
        {
            m_Tracker.Clear();
            int a = (int)axis;
            if (m_FillContainerRect != null)
            {
                m_Tracker.Add(this, m_FillRect, DrivenTransformProperties.Anchors);
                var min = Vector2.zero;
                var max = Vector2.one;
                if (m_FillImage != null && m_FillImage.type == Image.Type.Filled) m_FillImage.fillAmount = normalizedValue;
                else if (reverseValue) min[a] = 1f - normalizedValue;
                else max[a] = normalizedValue;
                m_FillRect.anchorMin = min;
                m_FillRect.anchorMax = max;
            }
            if (m_HandleContainerRect != null)
            {
                m_Tracker.Add(this, m_HandleRect, DrivenTransformProperties.Anchors);
                var min = Vector2.zero;
                var max = Vector2.one;
                min[a] = max[a] = reverseValue ? 1f - normalizedValue : normalizedValue;
                m_HandleRect.anchorMin = min;
                m_HandleRect.anchorMax = max;
            }
        }

        /// The value under the pointer, less the offset at which the handle was grabbed.
        void UpdateDrag(PointerEventData eventData, Camera cam)
        {
            var track = m_HandleContainerRect != null ? m_HandleContainerRect : m_FillContainerRect;
            int a = (int)axis;
            if (track == null || track.rect.size[a] <= 0f) return;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(track, eventData.position, cam, out var local)) return;
            local -= track.rect.position;
            float t = Mathf.Clamp01((local - grab)[a] / track.rect.size[a]);
            normalizedValue = reverseValue ? 1f - t : t;
        }

        bool MayDrag(PointerEventData eventData) => IsActive() && IsInteractable() && eventData.button == PointerEventData.InputButton.Left;

        /// Grabbing the handle keeps the grab offset; pressing the track jumps there.
        public override void OnPointerDown(PointerEventData eventData)
        {
            if (!MayDrag(eventData)) return;
            base.OnPointerDown(eventData);
            grab = Vector2.zero;
            var at = eventData.pointerPressRaycast.screenPosition;
            if (m_HandleContainerRect != null && RectTransformUtility.RectangleContainsScreenPoint(m_HandleRect, at, eventData.enterEventCamera))
            {
                if (RectTransformUtility.ScreenPointToLocalPointInRectangle(m_HandleRect, at, eventData.pressEventCamera, out var local)) grab = local;
            }
            else UpdateDrag(eventData, eventData.pressEventCamera);
        }

        public virtual void OnDrag(PointerEventData eventData)
        {
            if (!MayDrag(eventData)) return;
            UpdateDrag(eventData, eventData.pressEventCamera);
        }

        /// The arrow keys along the slider's axis step the value (unless explicit navigation leads
        /// elsewhere); others navigate.
        public override void OnMove(AxisEventData eventData)
        {
            if (!IsActive() || !IsInteractable())
            {
                base.OnMove(eventData);
                return;
            }
            switch (eventData.moveDir)
            {
                case MoveDirection.Left:
                    if (axis == Axis.Horizontal && FindSelectableOnLeft() == null) Set(reverseValue ? value + stepSize : value - stepSize);
                    else base.OnMove(eventData);
                    break;
                case MoveDirection.Right:
                    if (axis == Axis.Horizontal && FindSelectableOnRight() == null) Set(reverseValue ? value - stepSize : value + stepSize);
                    else base.OnMove(eventData);
                    break;
                case MoveDirection.Up:
                    if (axis == Axis.Vertical && FindSelectableOnUp() == null) Set(reverseValue ? value - stepSize : value + stepSize);
                    else base.OnMove(eventData);
                    break;
                case MoveDirection.Down:
                    if (axis == Axis.Vertical && FindSelectableOnDown() == null) Set(reverseValue ? value + stepSize : value - stepSize);
                    else base.OnMove(eventData);
                    break;
            }
        }

        /// Automatic navigation does not leave the slider along its own axis.
        public override Selectable FindSelectableOnLeft()
            => navigation.mode == Navigation.Mode.Automatic && axis == Axis.Horizontal ? null : base.FindSelectableOnLeft();

        public override Selectable FindSelectableOnRight()
            => navigation.mode == Navigation.Mode.Automatic && axis == Axis.Horizontal ? null : base.FindSelectableOnRight();

        public override Selectable FindSelectableOnUp()
            => navigation.mode == Navigation.Mode.Automatic && axis == Axis.Vertical ? null : base.FindSelectableOnUp();

        public override Selectable FindSelectableOnDown()
            => navigation.mode == Navigation.Mode.Automatic && axis == Axis.Vertical ? null : base.FindSelectableOnDown();

        public virtual void OnInitializePotentialDrag(PointerEventData eventData) => eventData.useDragThreshold = false;

        /// Changes the direction; with includeRectLayouts the slider's layout is flipped to match.
        public void SetDirection(Direction direction, bool includeRectLayouts)
        {
            var oldAxis = axis;
            bool oldReverse = reverseValue;
            this.direction = direction;
            if (!includeRectLayouts) return;
            if (axis != oldAxis) RectTransformUtility.FlipLayoutAxes(transform as RectTransform, true, true);
            if (reverseValue != oldReverse) RectTransformUtility.FlipLayoutOnAxis(transform as RectTransform, (int)axis, true, true);
        }
    }

    /// A scroll position (0 to 1) with a handle of `size`, set by dragging the handle or pressing
    /// the track.
    public partial class Scrollbar
    {
        public enum Axis { Horizontal = 0, Vertical = 1 }

        [NonSerialized] RectTransform m_ContainerRect;
        [NonSerialized] Vector2 grab;
        [NonSerialized] bool pressedOnTrack;
        /// A left press is down on the scrollbar and has not become a drag.
        [NonSerialized] bool pressHeld;
        [NonSerialized] bool everPressed;
        [NonSerialized] Coroutine pressRepeat;
        DrivenRectTransformTracker m_Tracker;

        protected Scrollbar()
        {
            m_Direction = Direction.LeftToRight;
            m_Size = 0.2f;
            m_OnValueChanged = new ScrollEvent();
        }

        public RectTransform handleRect
        {
            get => m_HandleRect;
            set { if (m_HandleRect == value) return; m_HandleRect = value; UpdateCachedReferences(); UpdateVisuals(); }
        }

        public Direction direction
        {
            get => m_Direction;
            set { if (m_Direction == value) return; m_Direction = value; UpdateVisuals(); }
        }

        /// The position, snapped to numberOfSteps when there are steps. It is not clamped: a
        /// ScrollRect's overshoot reaches it.
        public float value
        {
            get
            {
                float v = m_Value;
                if (m_NumberOfSteps > 1) v = Mathf.Round(v * (m_NumberOfSteps - 1)) / (m_NumberOfSteps - 1);
                return v;
            }
            set => Set(value);
        }

        public virtual void SetValueWithoutNotify(float input) => Set(input, false);

        public float size
        {
            get => m_Size;
            set
            {
                float v = Mathf.Clamp01(value);
                if (m_Size == v) return;
                m_Size = v;
                UpdateVisuals();
            }
        }

        public int numberOfSteps
        {
            get => m_NumberOfSteps;
            set { if (m_NumberOfSteps == value) return; m_NumberOfSteps = value; Set(m_Value); UpdateVisuals(); }
        }

        public ScrollEvent onValueChanged
        {
            get => m_OnValueChanged;
            set => m_OnValueChanged = value;
        }

        float stepSize => m_NumberOfSteps > 1 ? 1f / (m_NumberOfSteps - 1) : 0.1f;

        public virtual void Rebuild(CanvasUpdate executing) { }
        public virtual void LayoutComplete() { }
        public virtual void GraphicUpdateComplete() { }

        protected override void OnEnable()
        {
            base.OnEnable();
            UpdateCachedReferences();
            Set(m_Value, false);
            UpdateVisuals();
        }

        protected override void OnDisable()
        {
            m_Tracker.Clear();
            pressHeld = false;
            base.OnDisable();
        }

        void UpdateCachedReferences()
        {
            m_ContainerRect = m_HandleRect != null && m_HandleRect.parent != null ? m_HandleRect.parent.GetComponent<RectTransform>() : null;
        }

        void Set(float input, bool sendCallback = true)
        {
            float before = value;
            m_Value = input;
            if (before == value) return;
            UpdateVisuals();
            if (!sendCallback) return;
            UISystemProfilerApi.AddMarker("Scrollbar.value", this);
            m_OnValueChanged.Invoke(value);
        }

        protected override void OnRectTransformDimensionsChange()
        {
            base.OnRectTransformDimensionsChange();
            if (!IsActive()) return;
            UpdateVisuals();
        }

        Axis axis => m_Direction == Direction.LeftToRight || m_Direction == Direction.RightToLeft ? Axis.Horizontal : Axis.Vertical;

        bool reverseValue => m_Direction == Direction.RightToLeft || m_Direction == Direction.TopToBottom;

        /// The handle spans `size` of the track, at `value` of the rest.
        void UpdateVisuals()
        {
            m_Tracker.Clear();
            if (m_ContainerRect == null) return;
            m_Tracker.Add(this, m_HandleRect, DrivenTransformProperties.Anchors);
            var min = Vector2.zero;
            var max = Vector2.one;
            int a = (int)axis;
            // value - value * size, in floats, as measured (value * (1 - size) can differ in the
            // last bit).
            float clamped = Mathf.Clamp01(value);
            float start = clamped - clamped * size;
            if (reverseValue)
            {
                min[a] = 1f - start - size;
                max[a] = 1f - start;
            }
            else
            {
                min[a] = start;
                max[a] = start + size;
            }
            m_HandleRect.anchorMin = min;
            m_HandleRect.anchorMax = max;
        }

        /// The value that puts the handle's center at the screen point less `offset` (in the
        /// track's local units): with q the point's position along the track in the direction of
        /// the value, clamp01((q - size / 2) / (1 - size)). False when the point does not map
        /// onto the track or the handle fills it.
        bool ValueAt(Vector2 screen, Camera camera, Vector2 offset, out float result)
        {
            result = 0f;
            if (m_ContainerRect == null || size >= 1f) return false;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(m_ContainerRect, screen, camera, out var local)) return false;
            var rect = m_ContainerRect.rect;
            int a = (int)axis;
            float length = rect.size[a];
            if (length <= 0f) return false;
            // In the track's units: (q * length - handle / 2) / (length - handle).
            float along = local[a] - offset[a] - rect.min[a];
            if (reverseValue) along = length - along;
            float handle = length * size;
            result = Mathf.Clamp01((along - handle / 2f) / (length - handle));
            return true;
        }

        void UpdateDrag(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left) return;
            if (ValueAt(eventData.position, eventData.pressEventCamera, grab, out var v)) Set(v);
        }

        bool MayDrag(PointerEventData eventData) => IsActive() && IsInteractable() && eventData.button == PointerEventData.InputButton.Left;

        /// A drag keeps the point at which the handle was grabbed under the pointer; after a
        /// press on the track it drags the handle by its center.
        public virtual void OnBeginDrag(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Left) pressHeld = false;
            if (!MayDrag(eventData) || m_ContainerRect == null) return;
            grab = Vector2.zero;
            if (pressedOnTrack) return;
            var at = eventData.pointerPressRaycast.screenPosition;
            if (RectTransformUtility.RectangleContainsScreenPoint(m_HandleRect, at, eventData.enterEventCamera)
                && RectTransformUtility.ScreenPointToLocalPointInRectangle(m_HandleRect, at, eventData.pressEventCamera, out var local))
                grab = local - m_HandleRect.rect.center;
        }

        public virtual void OnDrag(PointerEventData eventData)
        {
            if (!MayDrag(eventData)) return;
            if (m_ContainerRect != null) UpdateDrag(eventData);
        }

        /// A press holds its point until the release or a drag: at once, and again at the end of
        /// every frame, a press point outside the handle centers the handle on it. A press on the
        /// track therefore centers the handle in that frame; one on the handle changes nothing
        /// until something else moves the handle off the point.
        public override void OnPointerDown(PointerEventData eventData)
        {
            if (!MayDrag(eventData)) return;
            base.OnPointerDown(eventData);
            var at = eventData.pointerPressRaycast.screenPosition;
            pressedOnTrack = m_ContainerRect != null && !RectTransformUtility.RectangleContainsScreenPoint(m_HandleRect, at, eventData.enterEventCamera);
            grab = Vector2.zero;
            pressHeld = true;
            everPressed = true;
            if (pressRepeat != null) StopCoroutine(pressRepeat);
            pressRepeat = StartCoroutine(ClickRepeat(at, eventData.enterEventCamera));
        }

        /// ClickRepeat(screenPosition, camera) with the point the event was pressed at
        /// (`pointerPressRaycast.screenPosition`) and its enter camera.
        protected IEnumerator ClickRepeat(PointerEventData eventData) => ClickRepeat(eventData.pointerPressRaycast.screenPosition, eventData.enterEventCamera);

        /// While a press holds (from a press until its release or a drag), each step puts the
        /// handle's center on the point when the handle does not cover it, then waits for the end
        /// of the frame. Once no press holds it ends; on a scrollbar never pressed, the first step
        /// throws NullReferenceException instead.
        protected IEnumerator ClickRepeat(Vector2 screenPosition, Camera camera)
        {
            while (pressHeld)
            {
                if (m_ContainerRect != null && !RectTransformUtility.RectangleContainsScreenPoint(m_HandleRect, screenPosition, camera)
                    && ValueAt(screenPosition, camera, Vector2.zero, out var v))
                    Set(v);
                yield return new WaitForEndOfFrame();
            }
            if (!everPressed) throw new NullReferenceException("routine is null");
        }

        /// Measured to have no effect of its own: a subclass may override it without calling it.
        protected virtual void Update() { }

        public override void OnPointerUp(PointerEventData eventData)
        {
            base.OnPointerUp(eventData);
            if (eventData.button == PointerEventData.InputButton.Left) pressHeld = false;
        }

        public override void OnMove(AxisEventData eventData)
        {
            if (!IsActive() || !IsInteractable())
            {
                base.OnMove(eventData);
                return;
            }
            switch (eventData.moveDir)
            {
                case MoveDirection.Left:
                    if (axis == Axis.Horizontal && FindSelectableOnLeft() == null) Set(Mathf.Clamp01(reverseValue ? value + stepSize : value - stepSize));
                    else base.OnMove(eventData);
                    break;
                case MoveDirection.Right:
                    if (axis == Axis.Horizontal && FindSelectableOnRight() == null) Set(Mathf.Clamp01(reverseValue ? value - stepSize : value + stepSize));
                    else base.OnMove(eventData);
                    break;
                case MoveDirection.Up:
                    if (axis == Axis.Vertical && FindSelectableOnUp() == null) Set(Mathf.Clamp01(reverseValue ? value - stepSize : value + stepSize));
                    else base.OnMove(eventData);
                    break;
                case MoveDirection.Down:
                    if (axis == Axis.Vertical && FindSelectableOnDown() == null) Set(Mathf.Clamp01(reverseValue ? value + stepSize : value - stepSize));
                    else base.OnMove(eventData);
                    break;
            }
        }

        public override Selectable FindSelectableOnLeft()
            => navigation.mode == Navigation.Mode.Automatic && axis == Axis.Horizontal ? null : base.FindSelectableOnLeft();

        public override Selectable FindSelectableOnRight()
            => navigation.mode == Navigation.Mode.Automatic && axis == Axis.Horizontal ? null : base.FindSelectableOnRight();

        public override Selectable FindSelectableOnUp()
            => navigation.mode == Navigation.Mode.Automatic && axis == Axis.Vertical ? null : base.FindSelectableOnUp();

        public override Selectable FindSelectableOnDown()
            => navigation.mode == Navigation.Mode.Automatic && axis == Axis.Vertical ? null : base.FindSelectableOnDown();

        public virtual void OnInitializePotentialDrag(PointerEventData eventData) => eventData.useDragThreshold = false;

        public void SetDirection(Direction direction, bool includeRectLayouts)
        {
            var oldAxis = axis;
            bool oldReverse = reverseValue;
            this.direction = direction;
            if (!includeRectLayouts) return;
            if (axis != oldAxis) RectTransformUtility.FlipLayoutAxes(transform as RectTransform, true, true);
            if (reverseValue != oldReverse) RectTransformUtility.FlipLayoutOnAxis(transform as RectTransform, (int)axis, true, true);
        }
    }
}
