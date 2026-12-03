/* The macOS crash window's accessibility (ARCHITECTURE §7, "The crash window"): the parts
 * crash_window_linux.c draws itself, given to VoiceOver and other Accessibility clients as
 * AppKit's NSAccessibilityElement instances under the window's content view.
 *
 * Plain C through the Objective-C runtime, so the executable links no AppKit (the game's processes
 * load it through SDL, the crash window too): a subclass of NSAccessibilityElement whose getters
 * ask crash_window_linux.c (cw_ax_host.describe) at each call, so the frames follow the layout and
 * the window's place on the screen; and SDL's content view and window classes (SDL3View,
 * SDL3Window: this process has the one window) given accessibilityChildren,
 * accessibilityFocusedUIElement and accessibilityHitTest: that answer with those elements. Methods
 * added to the classes, not a subclass swapped in under the objects: SDL observes the window with
 * key-value observing, whose own subclass is the window's class, and removing that observer at
 * SDL_DestroyWindow throws once the class is another. AXPress, AXFocused and the note's AXValue
 * reach the window's own paths (activate, set_focus, the note's text) on the main thread, inside
 * SDL's event pump, which is where AppKit serves Accessibility's requests. cw_ax_sync, after each
 * drawing, posts what changed: the layout (parts shown or hidden, moved), the focus, a value or a
 * title. */

#include "crash_a11y.h"

#include <CoreFoundation/CoreFoundation.h>
#include <CoreGraphics/CGGeometry.h>
#include <dlfcn.h>
#include <objc/message.h>
#include <objc/runtime.h>
#include <stdint.h>
#include <string.h>

#define PARTS_MOST 16

#if defined(__arm64__) || defined(__aarch64__)
#define BOOL_TYPE "B"
#else
#define BOOL_TYPE "c"
#endif

static cw_ax_host host;
static id window, view;
static id elements[PARTS_MOST];
static void (*post_notification)(id element, id name);

/* What cw_ax_sync last saw of each part. */
typedef struct
{
    int role, enabled, focused, checked, sel_from, sel_to;
    uint64_t title, value;
    float l, t, r, b;
} seen_part;
static seen_part seen[PARTS_MOST];
static int synced;

static SEL sel(const char *name) { return sel_registerName(name); }
static id send(id o, const char *name) { return ((id (*)(id, SEL))objc_msgSend)(o, sel(name)); }

/* What an override falls back to: the class's own method it replaced, else its superclass's. */
typedef struct
{
    Class cls;
    IMP was;
} override_t;
static override_t view_children_was, view_focused_was, view_hit_was, window_focused_was;

static void override(Class cls, const char *name, IMP imp, const char *types, override_t *o)
{
    o->cls = cls;
    o->was = NULL;
    if (class_addMethod(cls, sel(name), imp, types)) return;
    o->was = method_setImplementation(class_getInstanceMethod(cls, sel(name)), imp);
}

static id fall_back(const override_t *o, id self, SEL cmd)
{
    if (o->was) return ((id (*)(id, SEL))o->was)(self, cmd);
    struct objc_super up = { self, class_getSuperclass(o->cls) };
    return ((id (*)(struct objc_super *, SEL))objc_msgSendSuper)(&up, cmd);
}

static id cf(CFTypeRef r) { return r ? (id)(void *)CFAutorelease(r) : nil; }
static id string(const char *s) { return cf(CFStringCreateWithCString(NULL, s ? s : "", kCFStringEncodingUTF8)); }

static CGRect rect_send(id o, const char *name)
{
#if defined(__x86_64__)
    return ((CGRect (*)(id, SEL))objc_msgSend_stret)(o, sel(name));
#else
    return ((CGRect (*)(id, SEL))objc_msgSend)(o, sel(name));
#endif
}

static CGRect rect_send_rect(id o, const char *name, CGRect r, id other, int with_other)
{
#if defined(__x86_64__)
    if (with_other) return ((CGRect (*)(id, SEL, CGRect, id))objc_msgSend_stret)(o, sel(name), r, other);
    return ((CGRect (*)(id, SEL, CGRect))objc_msgSend_stret)(o, sel(name), r);
#else
    if (with_other) return ((CGRect (*)(id, SEL, CGRect, id))objc_msgSend)(o, sel(name), r, other);
    return ((CGRect (*)(id, SEL, CGRect))objc_msgSend)(o, sel(name), r);
#endif
}

static int part_of(id self)
{
    for (int i = 0; i < host.count; i++)
        if (elements[i] == self) return i;
    return -1;
}

static int describe(int part, cw_ax_part *p)
{
    memset(p, 0, sizeof *p);
    if (part < 0 || part >= host.count) return 0;
    host.describe(part, p);
    return p->role != CW_AX_NONE;
}

static void post(id element, const char *name)
{
    if (!post_notification || !element) return;
    CFStringRef s = CFStringCreateWithCString(NULL, name, kCFStringEncodingUTF8);
    if (!s) return;
    post_notification(element, (id)(void *)s);
    CFRelease(s);
}

/* A part's frame on the screen (AppKit's: points, from the bottom left of the main screen). */
static CGRect screen_frame(const cw_ax_part *p)
{
    CGRect none = { { 0, 0 }, { 0, 0 } };
    if (!view || !window) return none;
    CGRect bounds = rect_send(view, "bounds");
    CGRect in_window = rect_send_rect(view, "convertRect:toView:", bounds, nil, 1);
    CGRect content = rect_send_rect(window, "convertRectToScreen:", in_window, nil, 0);
    CGRect r = { { content.origin.x + p->l, content.origin.y + content.size.height - p->b }, { p->r - p->l, p->b - p->t } };
    return r;
}

static uint64_t hash(const char *s)
{
    uint64_t h = 1469598103934665603ull;
    for (; s && *s; s++) h = (h ^ (unsigned char)*s) * 1099511628211ull;
    return s ? h : 0;
}

/* ---- the elements ---------------------------------------------------------------------------- */

static CGRect el_frame(id self, SEL cmd)
{
    (void)cmd;
    cw_ax_part p;
    CGRect none = { { 0, 0 }, { 0, 0 } };
    return describe(part_of(self), &p) ? screen_frame(&p) : none;
}

static id el_role(id self, SEL cmd)
{
    (void)cmd;
    cw_ax_part p;
    describe(part_of(self), &p);
    switch (p.role)
    {
    case CW_AX_TEXT: return (id)(void *)CFSTR("AXStaticText");
    case CW_AX_BUTTON: return (id)(void *)CFSTR("AXButton");
    case CW_AX_CHECK: return (id)(void *)CFSTR("AXCheckBox");
    case CW_AX_AREA: return (id)(void *)CFSTR("AXTextArea");
    default: return (id)(void *)CFSTR("AXUnknown");
    }
}

static id el_title(id self, SEL cmd)
{
    (void)cmd;
    cw_ax_part p;
    if (!describe(part_of(self), &p) || (p.role != CW_AX_BUTTON && p.role != CW_AX_CHECK)) return nil;
    return string(p.title);
}

/* AXDescription: the note's placeholder, which says what to write there. */
static id el_label(id self, SEL cmd)
{
    (void)cmd;
    cw_ax_part p;
    if (!describe(part_of(self), &p) || p.role != CW_AX_AREA) return nil;
    return string(p.title);
}

static id el_placeholder(id self, SEL cmd) { return el_label(self, cmd); }

static id el_value(id self, SEL cmd)
{
    (void)cmd;
    cw_ax_part p;
    if (!describe(part_of(self), &p)) return nil;
    if (p.role == CW_AX_CHECK)
    {
        int v = p.checked != 0;
        return cf(CFNumberCreate(NULL, kCFNumberIntType, &v));
    }
    if (p.role == CW_AX_TEXT || p.role == CW_AX_AREA) return string(p.value);
    return nil;
}

/* UTF-16 units (Accessibility's ranges) in the first n bytes of s, and back. */
static long units_in(const char *s, int n)
{
    long u = 0;
    for (int i = 0; s && i < n && s[i]; i++)
        if (((unsigned char)s[i] & 0xC0) != 0x80) u += ((unsigned char)s[i] >= 0xF0) ? 2 : 1;
    return u;
}

static int bytes_for(const char *s, long units)
{
    int i = 0;
    long u = 0;
    while (s && s[i] && u < units)
    {
        u += ((unsigned char)s[i] >= 0xF0) ? 2 : 1;
        i++;
        while (s[i] && ((unsigned char)s[i] & 0xC0) == 0x80) i++;
    }
    return i;
}

typedef struct
{
    unsigned long location, length;
} range_t;

static range_t el_selected_range(id self, SEL cmd)
{
    (void)cmd;
    cw_ax_part p;
    range_t r = { 0, 0 };
    if (!describe(part_of(self), &p) || p.role != CW_AX_AREA) return r;
    long from = units_in(p.value, p.sel_from), to = units_in(p.value, p.sel_to);
    r.location = (unsigned long)from;
    r.length = (unsigned long)(to - from);
    return r;
}

static void el_set_selected_range(id self, SEL cmd, range_t r)
{
    (void)cmd;
    cw_ax_part p;
    int part = part_of(self);
    if (!describe(part, &p) || p.role != CW_AX_AREA || !host.select) return;
    int from = bytes_for(p.value, (long)r.location), to = bytes_for(p.value, (long)(r.location + r.length));
    host.select(part, from, to);
}

static id el_selected_text(id self, SEL cmd)
{
    (void)cmd;
    cw_ax_part p;
    if (!describe(part_of(self), &p) || p.role != CW_AX_AREA || !p.value) return nil;
    CFStringRef s = CFStringCreateWithBytes(NULL, (const UInt8 *)p.value + p.sel_from, p.sel_to - p.sel_from, kCFStringEncodingUTF8, false);
    return cf(s);
}

static long el_line(id self, SEL cmd)
{
    (void)cmd;
    cw_ax_part p;
    return describe(part_of(self), &p) && p.role == CW_AX_AREA ? p.line : 0;
}

static long el_characters(id self, SEL cmd)
{
    (void)cmd;
    cw_ax_part p;
    if (!describe(part_of(self), &p) || !p.value) return 0;
    CFStringRef s = CFStringCreateWithCString(NULL, p.value, kCFStringEncodingUTF8);
    long n = s ? (long)CFStringGetLength(s) : 0;
    if (s) CFRelease(s);
    return n;
}

static BOOL el_enabled(id self, SEL cmd)
{
    (void)cmd;
    cw_ax_part p;
    return describe(part_of(self), &p) && p.enabled;
}

static BOOL el_focused(id self, SEL cmd)
{
    (void)cmd;
    cw_ax_part p;
    return describe(part_of(self), &p) && p.focused;
}

static void el_set_focused(id self, SEL cmd, BOOL on)
{
    (void)cmd;
    cw_ax_part p;
    int part = part_of(self);
    if (on && describe(part, &p) && p.focusable && host.focus) host.focus(part);
}

static void el_set_value(id self, SEL cmd, id value)
{
    (void)cmd;
    cw_ax_part p;
    int part = part_of(self);
    if (!describe(part, &p) || p.role != CW_AX_AREA || !host.set_value || !value) return;
    if (CFGetTypeID((CFTypeRef)value) != CFStringGetTypeID()) return;
    static char text[12288];
    if (!CFStringGetCString((CFStringRef)(void *)value, text, sizeof text, kCFStringEncodingUTF8)) return;
    host.set_value(part, text);
}

static BOOL el_press(id self, SEL cmd)
{
    (void)cmd;
    cw_ax_part p;
    int part = part_of(self);
    if (!describe(part, &p) || (p.role != CW_AX_BUTTON && p.role != CW_AX_CHECK) || !p.enabled) return NO;
    host.press(part);
    return YES;
}

static BOOL el_allowed(id self, SEL cmd, SEL asked)
{
    cw_ax_part p;
    int shown = describe(part_of(self), &p);
    if (asked == sel("accessibilityPerformPress")) return shown && (p.role == CW_AX_BUTTON || p.role == CW_AX_CHECK);
    if (asked == sel("setAccessibilityValue:")) return shown && p.role == CW_AX_AREA;
    if (asked == sel("setAccessibilityFocused:")) return shown && p.focusable;
    if (asked == sel("accessibilityPlaceholderValue") || asked == sel("accessibilityNumberOfCharacters") || asked == sel("accessibilitySelectedTextRange")
        || asked == sel("setAccessibilitySelectedTextRange:") || asked == sel("accessibilitySelectedText")
        || asked == sel("accessibilityInsertionPointLineNumber"))
        return shown && p.role == CW_AX_AREA;
    struct objc_super up = { self, class_getSuperclass(object_getClass(self)) };
    return ((BOOL (*)(struct objc_super *, SEL, SEL))objc_msgSendSuper)(&up, cmd, asked);
}

/* ---- the content view ------------------------------------------------------------------------ */

static id view_children(id self, SEL cmd)
{
    if (self != view) return fall_back(&view_children_was, self, cmd);
    const void *shown[PARTS_MOST];
    CFIndex n = 0;
    cw_ax_part p;
    for (int i = 0; i < host.count; i++)
        if (describe(i, &p)) shown[n++] = elements[i];
    return cf(CFArrayCreate(NULL, shown, n, &kCFTypeArrayCallBacks));
}

static id focused_element(void)
{
    cw_ax_part p;
    for (int i = 0; i < host.count; i++)
        if (describe(i, &p) && p.focused) return elements[i];
    return nil;
}

static id view_focused(id self, SEL cmd)
{
    id e = self == view ? focused_element() : nil;
    return e ? e : fall_back(&view_focused_was, self, cmd);
}

/* The window's too: AppKit asks it, not its first responder, when the application is not active. */
static id window_focused(id self, SEL cmd)
{
    id e = self == window ? focused_element() : nil;
    return e ? e : fall_back(&window_focused_was, self, cmd);
}

static id view_hit(id self, SEL cmd, CGPoint at)
{
    cw_ax_part p;
    for (int i = self == view ? host.count - 1 : -1; i >= 0; i--)
    {
        if (!describe(i, &p)) continue;
        CGRect r = screen_frame(&p);
        if (at.x >= r.origin.x && at.x < r.origin.x + r.size.width && at.y >= r.origin.y && at.y < r.origin.y + r.size.height) return elements[i];
    }
    if (view_hit_was.was) return ((id (*)(id, SEL, CGPoint))view_hit_was.was)(self, cmd, at);
    struct objc_super up = { self, class_getSuperclass(view_hit_was.cls) };
    return ((id (*)(struct objc_super *, SEL, CGPoint))objc_msgSendSuper)(&up, cmd, at);
}

/* ---- set-up and changes ---------------------------------------------------------------------- */

#define RECT_TYPE "{CGRect={CGPoint=dd}{CGSize=dd}}"

int cw_ax_open(void *nswindow, const cw_ax_host *given)
{
    if (!nswindow || !given || given->count <= 0 || given->count > PARTS_MOST) return 0;
    Class element_base = objc_getClass("NSAccessibilityElement");
    post_notification = (void (*)(id, id))dlsym(RTLD_DEFAULT, "NSAccessibilityPostNotification");
    window = (id)nswindow;
    view = send(window, "contentView");
    if (!element_base || !view) return 0;
    host = *given;

    Class element = objc_allocateClassPair(element_base, "MoonoCrashElement", 0);
    if (!element) return 0;
    class_addMethod(element, sel("accessibilityFrame"), (IMP)el_frame, RECT_TYPE "@:");
    class_addMethod(element, sel("accessibilityRole"), (IMP)el_role, "@@:");
    class_addMethod(element, sel("accessibilityTitle"), (IMP)el_title, "@@:");
    class_addMethod(element, sel("accessibilityLabel"), (IMP)el_label, "@@:");
    class_addMethod(element, sel("accessibilityPlaceholderValue"), (IMP)el_placeholder, "@@:");
    class_addMethod(element, sel("accessibilityValue"), (IMP)el_value, "@@:");
    class_addMethod(element, sel("accessibilityNumberOfCharacters"), (IMP)el_characters, "q@:");
    class_addMethod(element, sel("accessibilitySelectedTextRange"), (IMP)el_selected_range, "{_NSRange=QQ}@:");
    class_addMethod(element, sel("setAccessibilitySelectedTextRange:"), (IMP)el_set_selected_range, "v@:{_NSRange=QQ}");
    class_addMethod(element, sel("accessibilitySelectedText"), (IMP)el_selected_text, "@@:");
    class_addMethod(element, sel("accessibilityInsertionPointLineNumber"), (IMP)el_line, "q@:");
    class_addMethod(element, sel("isAccessibilityEnabled"), (IMP)el_enabled, BOOL_TYPE "@:");
    class_addMethod(element, sel("isAccessibilityFocused"), (IMP)el_focused, BOOL_TYPE "@:");
    class_addMethod(element, sel("setAccessibilityFocused:"), (IMP)el_set_focused, "v@:" BOOL_TYPE);
    class_addMethod(element, sel("setAccessibilityValue:"), (IMP)el_set_value, "v@:@");
    class_addMethod(element, sel("accessibilityPerformPress"), (IMP)el_press, BOOL_TYPE "@:");
    class_addMethod(element, sel("isAccessibilitySelectorAllowed:"), (IMP)el_allowed, BOOL_TYPE "@::");
    objc_registerClassPair(element);

    /* [o class], not object_getClass: key-value observing's subclass hides behind it */
    Class view_class = (Class)send(view, "class"), window_class = (Class)send(window, "class");
    override(view_class, "accessibilityChildren", (IMP)view_children, "@@:", &view_children_was);
    override(view_class, "accessibilityFocusedUIElement", (IMP)view_focused, "@@:", &view_focused_was);
    override(view_class, "accessibilityHitTest:", (IMP)view_hit, "@@:{CGPoint=dd}", &view_hit_was);
    override(window_class, "accessibilityFocusedUIElement", (IMP)window_focused, "@@:", &window_focused_was);

    for (int i = 0; i < host.count; i++)
    {
        elements[i] = send((id)element, "new");
        ((void (*)(id, SEL, id))objc_msgSend)(elements[i], sel("setAccessibilityParent:"), view);
    }
    synced = 0;
    cw_ax_sync();
    return 1;
}

void cw_ax_sync(void)
{
    if (!view) return;
    int layout = 0, focused = -1;
    for (int i = 0; i < host.count; i++)
    {
        cw_ax_part p;
        describe(i, &p);
        seen_part now = { p.role, p.enabled, p.focused, p.checked, p.sel_from, p.sel_to, hash(p.title), hash(p.value), p.l, p.t, p.r, p.b };
        seen_part was = seen[i];
        seen[i] = now;
        if (p.role != CW_AX_NONE && p.focused) focused = i;
        if (!synced) continue;
        if (now.role != was.role)
        {
            layout = 1;
            post(elements[i], now.role == CW_AX_NONE ? "AXUIElementDestroyed" : "AXCreated");
            continue;
        }
        if (now.role == CW_AX_NONE) continue;
        if (now.l != was.l || now.t != was.t || now.r != was.r || now.b != was.b) layout = 1;
        if (now.value != was.value || now.checked != was.checked) post(elements[i], "AXValueChanged");
        if (now.role == CW_AX_AREA && (now.value != was.value || now.sel_from != was.sel_from || now.sel_to != was.sel_to))
            post(elements[i], "AXSelectedTextChanged");
        if (now.title != was.title) post(elements[i], "AXTitleChanged");
        if (now.focused && !was.focused) post(elements[i], "AXFocusedUIElementChanged");
    }
    if (!synced && focused >= 0) post(elements[focused], "AXFocusedUIElementChanged");
    if (layout) post(window, "AXLayoutChanged");
    synced = 1;
}
