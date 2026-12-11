#define _GNU_SOURCE
#include <dirent.h>
#include <errno.h>
#include <fcntl.h>
#include <limits.h>
#include <poll.h>
#include <signal.h>
#include <stdbool.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/prctl.h>
#include <sys/signalfd.h>
#include <sys/stat.h>
#include <sys/wait.h>
#include <unistd.h>

static int setup_error(const char *operation)
{
    perror(operation);
    return 125;
}

static int keep_above_stdio(int fd)
{
    if (fd < 0 || fd > STDERR_FILENO) return fd;
    int copy = fcntl(fd, F_DUPFD_CLOEXEC, STDERR_FILENO + 1);
    close(fd);
    return copy;
}

struct control_state {
    char line[7];
    size_t length;
    bool drained;
};

static bool read_control(int fd, struct control_state *state)
{
    for (;;) {
        char data[64];
        ssize_t size = read(fd, data, sizeof(data));
        if (size < 0 && errno == EINTR) continue;
        if (size < 0 && errno == EAGAIN) return true;
        if (size <= 0) return false;

        for (ssize_t i = 0; i < size; i++) {
            if (data[i] == '\n') {
                if (state->length != sizeof(state->line) || memcmp(state->line, "drained", sizeof(state->line)) != 0)
                    return false; // Cancel, or a malformed event on the private channel.
                state->drained = true;
                state->length = 0;
            } else {
                if (state->length == sizeof(state->line)) return false;
                state->line[state->length++] = data[i];
            }
        }
    }
}

static bool reap_children(pid_t command, int *command_status)
{
    for (;;) {
        int status;
        pid_t child = waitpid(-1, &status, WNOHANG);
        if (child < 0 && errno == EINTR) continue;
        if (child <= 0) return child == 0;
        if (child == command)
            *command_status = WIFEXITED(status) ? WEXITSTATUS(status) : 128 + WTERMSIG(status);
    }
}

static void signal_children(void)
{
    DIR *processes = opendir("/proc");
    if (!processes) return;

    struct dirent *entry;
    while ((entry = readdir(processes))) {
        if (entry->d_name[0] < '0' || entry->d_name[0] > '9') continue;
        char *end;
        long pid = strtol(entry->d_name, &end, 10);
        if (*end || pid < 1 || pid > INT_MAX) continue;

        // waitid proves this is our child. Even if it exits immediately after this
        // check, its PID cannot be reused until this single-threaded parent reaps it.
        siginfo_t info = {0};
        int waited;
        do {
            waited = waitid(P_PID, (id_t)pid, &info, WEXITED | WNOHANG | WNOWAIT);
        } while (waited < 0 && errno == EINTR);
        if (waited == 0 && info.si_pid == 0) (void)kill((pid_t)pid, SIGKILL);
    }
    closedir(processes);
}

static int supervise(int control, int signals, pid_t command, struct control_state *state)
{
    struct pollfd watched[] = {{.fd = control, .events = POLLIN}, {.fd = signals, .events = POLLIN}};
    int command_status = -1;
    int cancellation = 0;
    for (;;) {
        bool have_children = reap_children(command, &command_status);
        if (cancellation) {
            if (!have_children) return cancellation;
            // Killing a direct child may adopt more descendants on the next pass.
            signal_children();
        } else {
            if (state->drained && command_status >= 0) return command_status;
            if (!have_children && command_status < 0) return 125;
        }

        int ready = poll(watched, sizeof(watched) / sizeof(watched[0]), cancellation ? 10 : -1);
        if (ready < 0) {
            if (errno != EINTR) cancellation = 125;
            continue;
        }
        if (watched[0].revents && !read_control(control, state)) {
            if (!cancellation) cancellation = 130;
            watched[0].fd = -1;
        }
        if (watched[1].revents) {
            struct signalfd_siginfo info;
            if (read(signals, &info, sizeof(info)) == (ssize_t)sizeof(info) && info.ssi_signo != SIGCHLD)
                cancellation = 128 + (int)info.ssi_signo;
        }
    }
}

int main(int argc, char **argv)
{
    if (argc < 4 || argv[3][0] != '/' || (strcmp(argv[2], "group") != 0 && strcmp(argv[2], "foreground") != 0)) {
        fputs("Usage: branches-git-supervisor <control-fifo> <group|foreground> <absolute-command> [args...]\n", stderr);
        return 125;
    }

    if (strcmp(argv[2], "group") == 0 && getsid(0) != getpid() && setsid() < 0) return setup_error("setsid");
    if (prctl(PR_SET_CHILD_SUBREAPER, 1L, 0L, 0L, 0L) < 0) return setup_error("PR_SET_CHILD_SUBREAPER");
    int control = keep_above_stdio(open(argv[1], O_RDONLY | O_NONBLOCK | O_CLOEXEC | O_NOFOLLOW));
    if (control < 0) return setup_error("open control FIFO");
    struct stat control_stat;
    if (fstat(control, &control_stat) < 0) return setup_error("stat control FIFO");
    if (!S_ISFIFO(control_stat.st_mode)) {
        fputs("branches-git-supervisor: control path is not a FIFO\n", stderr);
        return 125;
    }

    struct control_state state = {0};
    if (!read_control(control, &state)) return 130;

    sigset_t watched, previous_mask;
    sigemptyset(&watched);
    sigaddset(&watched, SIGCHLD);
    sigaddset(&watched, SIGINT);
    sigaddset(&watched, SIGTERM);
    sigaddset(&watched, SIGHUP);
    if (sigprocmask(SIG_BLOCK, &watched, &previous_mask) < 0) return setup_error("sigprocmask");
    struct sigaction previous_sigchld, default_sigchld = {.sa_handler = SIG_DFL};
    sigemptyset(&default_sigchld.sa_mask);
    if (sigaction(SIGCHLD, &default_sigchld, &previous_sigchld) < 0) return setup_error("sigaction SIGCHLD");
    int signals = keep_above_stdio(signalfd(-1, &watched, SFD_CLOEXEC | SFD_NONBLOCK));
    if (signals < 0) return setup_error("signalfd");

    pid_t child = fork();
    if (child < 0) return setup_error("fork");
    if (child == 0) {
        close(control);
        close(signals);
        if (sigaction(SIGCHLD, &previous_sigchld, NULL) < 0 || sigprocmask(SIG_SETMASK, &previous_mask, NULL) < 0)
            _exit(setup_error("restore child signal handling"));
        execv(argv[3], &argv[3]);
        int error = errno;
        perror(argv[3]);
        _exit(error == ENOENT ? 127 : 126);
    }

    // Only Git and its descendants may hold the pipes. The supervisor is kept alive by the control FIFO.
    close(STDIN_FILENO);
    close(STDOUT_FILENO);
    close(STDERR_FILENO);
    return supervise(control, signals, child, &state);
}
