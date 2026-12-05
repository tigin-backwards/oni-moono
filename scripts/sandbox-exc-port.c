/* Runs a command holding a Mach exception port of its own for EXC_BAD_ACCESS and
 * EXC_BAD_INSTRUCTION on its task, as Steam's start of a game measured (docs/SANDBOX-MACOS.md):
 * the command's processes inherit it, and the sandboxed game must not keep it. Each exception
 * message is answered KERN_FAILURE, so the kernel goes on to the signal as if the port weren't
 * there (the .NET runtime takes faults as signals: an unanswered port would hang it). Exits with
 * the command's code. macOS only; scripts/sandbox-check-mac.sh's redteam case builds it.
 *   cc -o exc-port scripts/sandbox-exc-port.c && ./exc-port CMD [ARG...] */
#include <mach/mach.h>
#include <pthread.h>
#include <spawn.h>
#include <stdio.h>
#include <string.h>
#include <sys/wait.h>

extern char **environ;
static mach_port_t port;

static void *serve(void *unused)
{
    (void)unused;
    union { mach_msg_header_t header; char bytes[4096]; } request;
    for (;;)
    {
        memset(&request, 0, sizeof request);
        if (mach_msg(&request.header, MACH_RCV_MSG, 0, sizeof request, port, MACH_MSG_TIMEOUT_NONE, MACH_PORT_NULL) != MACH_MSG_SUCCESS) continue;
        struct { mach_msg_header_t header; NDR_record_t ndr; kern_return_t code; } reply = { 0 };
        reply.header.msgh_bits = MACH_MSGH_BITS(MACH_MSGH_BITS_REMOTE(request.header.msgh_bits), 0);
        reply.header.msgh_size = sizeof reply;
        reply.header.msgh_remote_port = request.header.msgh_remote_port;
        reply.header.msgh_id = request.header.msgh_id + 100;
        reply.ndr = NDR_record;
        reply.code = KERN_FAILURE;
        mach_msg(&reply.header, MACH_SEND_MSG, sizeof reply, 0, MACH_PORT_NULL, MACH_MSG_TIMEOUT_NONE, MACH_PORT_NULL);
    }
    return NULL;
}

int main(int argc, char **argv)
{
    if (argc < 2) { fprintf(stderr, "usage: exc-port CMD [ARG...]\n"); return 2; }
    kern_return_t kr = mach_port_allocate(mach_task_self(), MACH_PORT_RIGHT_RECEIVE, &port);
    if (kr == KERN_SUCCESS) kr = mach_port_insert_right(mach_task_self(), port, port, MACH_MSG_TYPE_MAKE_SEND);
    pthread_t thread;
    if (kr == KERN_SUCCESS) kr = pthread_create(&thread, NULL, serve, NULL) == 0 ? KERN_SUCCESS : KERN_FAILURE;
    if (kr == KERN_SUCCESS) kr = task_set_exception_ports(mach_task_self(), EXC_MASK_BAD_ACCESS | EXC_MASK_BAD_INSTRUCTION, port, EXCEPTION_DEFAULT, THREAD_STATE_NONE);
    if (kr != KERN_SUCCESS) { fprintf(stderr, "exc-port: %s\n", mach_error_string(kr)); return 1; }
    pid_t child;
    if (posix_spawn(&child, argv[1], NULL, NULL, argv + 1, environ) != 0) { perror("exc-port: posix_spawn"); return 127; }
    int status;
    while (waitpid(child, &status, 0) < 0) { }
    return WIFEXITED(status) ? WEXITSTATUS(status) : 128 + WTERMSIG(status);
}
