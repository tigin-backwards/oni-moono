/* The runtime's crash report, createdump's .crashreport.json (crash_report.h), read by the Linux
 * and the macOS watchers (crash_linux.c, crash_mac.c). */

#include <fcntl.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/stat.h>
#include <unistd.h>
#include "crash_report.h"

#define FRAMES_MOST 24

static const char *file_part(const char *path)
{
    const char *slash = strrchr(path, '/');
    return slash ? slash + 1 : path;
}

/* A little JSON reader: the report's threads and their frames are all it needs. */
typedef struct { const char *at, *end; } json_t;

static void json_space(json_t *j) { while (j->at < j->end && (*j->at == ' ' || *j->at == '\n' || *j->at == '\r' || *j->at == '\t')) j->at++; }

/* A string's text (escapes kept but \" and \\ undone) into out; 1 when it was a string. */
static int json_string(json_t *j, char *out, size_t most)
{
    json_space(j);
    if (j->at >= j->end || *j->at != '"') return 0;
    j->at++;
    size_t n = 0;
    while (j->at < j->end && *j->at != '"')
    {
        char c = *j->at++;
        if (c == '\\' && j->at < j->end) c = *j->at++;
        if (n + 1 < most) out[n++] = c;
    }
    if (most) out[n] = 0;
    if (j->at < j->end) j->at++;
    return 1;
}

static void json_skip(json_t *j)
{
    json_space(j);
    if (j->at >= j->end) return;
    char c = *j->at;
    if (c == '"') { char none[1]; json_string(j, none, 0); return; }
    if (c == '{' || c == '[')
    {
        int depth = 0;
        do
        {
            c = *j->at;
            if (c == '"') { char none[1]; json_string(j, none, 0); continue; }
            if (c == '{' || c == '[') depth++;
            else if (c == '}' || c == ']') depth--;
            j->at++;
        } while (depth > 0 && j->at < j->end);
        return;
    }
    while (j->at < j->end && *j->at != ',' && *j->at != '}' && *j->at != ']') j->at++;
}

/* Into the object at j: calls `field` with each key, which reads or skips the value. */
typedef void (*json_field_fn)(json_t *j, const char *key, void *context);

static void json_object(json_t *j, json_field_fn field, void *context)
{
    json_space(j);
    if (j->at >= j->end || *j->at != '{') { json_skip(j); return; }
    j->at++;
    for (;;)
    {
        char key[64];
        json_space(j);
        if (j->at < j->end && *j->at == '}') { j->at++; return; }
        if (!json_string(j, key, sizeof key)) { json_skip(j); return; }
        json_space(j);
        if (j->at < j->end && *j->at == ':') j->at++;
        const char *before = j->at;
        field(j, key, context);
        if (j->at == before) json_skip(j);
        json_space(j);
        if (j->at < j->end && *j->at == ',') { j->at++; continue; }
        if (j->at < j->end && *j->at == '}') { j->at++; return; }
        return;
    }
}

static void json_array(json_t *j, json_field_fn element, void *context)
{
    json_space(j);
    if (j->at >= j->end || *j->at != '[') { json_skip(j); return; }
    j->at++;
    for (;;)
    {
        json_space(j);
        if (j->at < j->end && *j->at == ']') { j->at++; return; }
        const char *before = j->at;
        element(j, NULL, context);
        if (j->at == before) json_skip(j);
        json_space(j);
        if (j->at < j->end && *j->at == ',') { j->at++; continue; }
        if (j->at < j->end && *j->at == ']') j->at++;
        return;
    }
}

#define REPORT_FRAMES 128

typedef struct
{
    int managed;
    uint64_t address, offset;
    char module[64], method[160];
} report_frame_t;

typedef struct
{
    int crashed;
    int count;
    report_frame_t frames[REPORT_FRAMES];
} report_thread_t;

typedef struct
{
    report_thread_t current, crashed;
    int found;
} report_t;

static uint64_t json_number_text(const char *text) { return strtoull(text, NULL, 0); }

static void frame_field(json_t *j, const char *key, void *context)
{
    report_frame_t *f = (report_frame_t *)context;
    char value[256];
    if (strcmp(key, "is_managed") == 0) { json_space(j); if (json_string(j, value, sizeof value)) f->managed = strcmp(value, "true") == 0; else { f->managed = j->at < j->end && *j->at == 't'; json_skip(j); } }
    else if (strcmp(key, "native_address") == 0 && json_string(j, value, sizeof value)) f->address = json_number_text(value);
    else if (strcmp(key, "native_image_offset") == 0 && json_string(j, value, sizeof value)) f->offset = json_number_text(value);
    else if (strcmp(key, "native_module") == 0 && json_string(j, value, sizeof value)) snprintf(f->module, sizeof f->module, "%s", file_part(value));
    else if (strcmp(key, "method_name") == 0 && json_string(j, value, sizeof value)) snprintf(f->method, sizeof f->method, "%s", value);
    else if (strcmp(key, "class_name") == 0 && json_string(j, value, sizeof value) && !f->method[0])
    {
        /* method_name comes after class_name in the report: keep the class to prefix it */
        snprintf(f->method, sizeof f->method, "%s.", value);
    }
    else json_skip(j);
}

static void frame_element(json_t *j, const char *key, void *context)
{
    (void)key;
    report_thread_t *t = (report_thread_t *)context;
    report_frame_t f;
    memset(&f, 0, sizeof f);
    json_object(j, frame_field, &f);
    if (t->count < REPORT_FRAMES) t->frames[t->count++] = f;
}

static void thread_field(json_t *j, const char *key, void *context)
{
    report_thread_t *t = (report_thread_t *)context;
    char value[32];
    if (strcmp(key, "crashed") == 0)
    {
        json_space(j);
        if (json_string(j, value, sizeof value)) t->crashed = strcmp(value, "true") == 0;
        else { t->crashed = j->at < j->end && *j->at == 't'; json_skip(j); }
    }
    else if (strcmp(key, "stack_frames") == 0) json_array(j, frame_element, t);
    else json_skip(j);
}

static void thread_element(json_t *j, const char *key, void *context)
{
    (void)key;
    report_t *r = (report_t *)context;
    memset(&r->current, 0, sizeof r->current);
    json_object(j, thread_field, &r->current);
    if (r->current.crashed && !r->found) { r->crashed = r->current; r->found = 1; }
}

static void payload_field(json_t *j, const char *key, void *context)
{
    if (strcmp(key, "threads") == 0) json_array(j, thread_element, context);
    else json_skip(j);
}

static void top_field(json_t *j, const char *key, void *context)
{
    if (strcmp(key, "payload") == 0) json_object(j, payload_field, context);
    else json_skip(j);
}

static report_t report;

/* The crashed thread's frames from the report at `path`; 0 when none. */
int crash_report_read(const char *path)
{
    int fd = open(path, O_RDONLY | O_CLOEXEC);
    if (fd < 0) return 0;
    struct stat s;
    if (fstat(fd, &s) != 0 || s.st_size <= 0 || s.st_size > 64 * 1024 * 1024) { close(fd); return 0; }
    char *text = malloc((size_t)s.st_size);
    ssize_t got = text ? read(fd, text, (size_t)s.st_size) : -1;
    close(fd);
    if (got <= 0) { free(text); return 0; }
    json_t j = { text, text + got };
    memset(&report, 0, sizeof report);
    json_object(&j, top_field, &report);
    free(text);
    return report.found && report.crashed.count > 0;
}

/* The stack line and the managed frames from the report (crash_report.h). */
void crash_report_put_stack(crash_out *o, uint64_t fault_ip)
{
    report_thread_t *t = &report.crashed;
    int from = 0;
    if (fault_ip)
        for (int i = 0; i < t->count; i++)
            if (t->frames[i].address == fault_ip) { from = i; break; }
    crash_put(o, "[engine] native crash stack: ");
    int groups = 0, i = from;
    for (; i < t->count && groups < FRAMES_MOST; groups++)
    {
        report_frame_t *f = &t->frames[i];
        int run = 1;
        if (f->managed) while (i + run < t->count && t->frames[i + run].managed) run++;
        else while (i + run < t->count && !t->frames[i + run].managed && t->frames[i + run].address == f->address) run++;
        if (groups) crash_put(o, ", ");
        if (f->managed) { crash_put_dec(o, (uint64_t)run); crash_put(o, run == 1 ? " frame of generated code" : " frames of generated code"); }
        else
        {
            if (f->module[0]) { crash_put(o, f->module); crash_put(o, "+"); crash_put_hex(o, f->offset, 1); }
            else crash_put_hex(o, f->address, 1);
            if (run > 1) { crash_put(o, " (x"); crash_put_dec(o, (uint64_t)run); crash_put(o, ")"); }
        }
        i += run;
    }
    if (i < t->count) crash_put(o, ", ...");
    crash_put(o, "\n");
    int managed = 0;
    for (i = from; i < t->count && managed < 12; i++)
        if (t->frames[i].managed && t->frames[i].method[0])
        {
            crash_put(o, "[engine] native crash: managed:    at ");
            crash_put(o, t->frames[i].method);
            crash_put(o, "\n");
            managed++;
        }
}
