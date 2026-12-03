/* The crash window's accessibility (crash_a11y_mac.c on macOS): what crash_window_linux.c tells
 * it about each part, and what it does when VoiceOver or another assistive client acts. */

#ifndef CRASH_A11Y_H
#define CRASH_A11Y_H

enum { CW_AX_NONE, CW_AX_TEXT, CW_AX_BUTTON, CW_AX_CHECK, CW_AX_AREA };

typedef struct
{
    int role;              /* CW_AX_*; NONE: not shown now */
    const char *title;     /* a button's or the check box's label; the note's placeholder */
    const char *value;     /* a static text's text; the note's text */
    int enabled, focusable, focused, checked;
    int sel_from, sel_to;  /* the note: its selection, byte offsets in value (equal: the caret) */
    int line;              /* the note: the caret's line, from 0 */
    float l, t, r, b;      /* the frame in the window's content: points from its top left */
} cw_ax_part;

typedef struct
{
    int count;                                     /* parts 0 to count - 1, at most 16 */
    void (*describe)(int part, cw_ax_part *out);   /* out is zeroed before */
    void (*press)(int part);
    void (*focus)(int part);
    void (*set_value)(int part, const char *text);
    void (*select)(int part, int from, int to);    /* byte offsets in value; to is the caret */
} cw_ax_host;

/* Gives the window (an NSWindow) its elements; 0 when AppKit is not there to give them. */
int cw_ax_open(void *nswindow, const cw_ax_host *host);
/* After a change the window drew: the notifications for what changed since the last call. */
void cw_ax_sync(void);

#endif
