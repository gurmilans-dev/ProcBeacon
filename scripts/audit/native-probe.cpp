// Audit-only witness: uses actual Windows SDK types, no ProcBeacon parser or managed interop.
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <iphlpapi.h>
#include <cstddef>
#include <cstdio>
#include <cstdlib>
#include <stdexcept>
#include <vector>

static_assert(sizeof(MIB_TCPROW_OWNER_PID) == 24);
static_assert(sizeof(MIB_TCP6ROW_OWNER_PID) == 56);
static_assert(sizeof(MIB_UDPROW_OWNER_PID) == 12);
static_assert(sizeof(MIB_UDP6ROW_OWNER_PID) == 28);
static_assert(offsetof(MIB_TCPTABLE_OWNER_PID, table) == 4);
static_assert(offsetof(MIB_TCP6TABLE_OWNER_PID, table) == 4);
static_assert(offsetof(MIB_UDPTABLE_OWNER_PID, table) == 4);
static_assert(offsetof(MIB_UDP6TABLE_OWNER_PID, table) == 4);
static_assert(offsetof(MIB_TCPROW_OWNER_PID, dwState) == 0);
static_assert(offsetof(MIB_TCP6ROW_OWNER_PID, dwState) == 48);
static_assert(alignof(MIB_TCPROW_OWNER_PID) == 4 && alignof(MIB_TCP6ROW_OWNER_PID) == 4);
static_assert(alignof(MIB_UDPROW_OWNER_PID) == 4 && alignof(MIB_UDP6ROW_OWNER_PID) == 4);
static_assert(offsetof(MIB_TCPROW_OWNER_PID, dwLocalAddr) == 4);
static_assert(offsetof(MIB_TCPROW_OWNER_PID, dwLocalPort) == 8);
static_assert(offsetof(MIB_TCPROW_OWNER_PID, dwRemoteAddr) == 12);
static_assert(offsetof(MIB_TCPROW_OWNER_PID, dwRemotePort) == 16);
static_assert(offsetof(MIB_TCPROW_OWNER_PID, dwOwningPid) == 20);
static_assert(offsetof(MIB_TCP6ROW_OWNER_PID, dwLocalScopeId) == 16);
static_assert(offsetof(MIB_TCP6ROW_OWNER_PID, dwLocalPort) == 20);
static_assert(offsetof(MIB_TCP6ROW_OWNER_PID, ucRemoteAddr) == 24);
static_assert(offsetof(MIB_TCP6ROW_OWNER_PID, dwRemoteScopeId) == 40);
static_assert(offsetof(MIB_TCP6ROW_OWNER_PID, dwRemotePort) == 44);
static_assert(offsetof(MIB_TCP6ROW_OWNER_PID, dwOwningPid) == 52);
static_assert(offsetof(MIB_UDPROW_OWNER_PID, dwLocalPort) == 4);
static_assert(offsetof(MIB_UDPROW_OWNER_PID, dwOwningPid) == 8);
static_assert(offsetof(MIB_UDP6ROW_OWNER_PID, dwLocalScopeId) == 16);
static_assert(offsetof(MIB_UDP6ROW_OWNER_PID, dwLocalPort) == 20);
static_assert(offsetof(MIB_UDP6ROW_OWNER_PID, dwOwningPid) == 24);

template<class Query> std::vector<BYTE> read_table(Query query)
{
    DWORD size = 0;
    DWORD status = query(nullptr, &size);
    if (status != ERROR_INSUFFICIENT_BUFFER)
        throw std::runtime_error("Native size query failed");
    for (int attempt = 0; attempt < 5; ++attempt)
    {
        if (size < sizeof(DWORD) || size > 64 * 1024 * 1024)
            throw std::runtime_error("Invalid native size");
        std::vector<BYTE> bytes(size);
        status = query(bytes.data(), &size);
        if (status == ERROR_INSUFFICIENT_BUFFER)
            continue;
        if (status != NO_ERROR)
            throw std::runtime_error("Native data query failed");
        return bytes;
    }
    throw std::runtime_error("Native table kept growing");
}

static void tcp_row(DWORD port, DWORD remotePort, DWORD state, DWORD pid, DWORD scope, DWORD remoteScope, bool& first)
{
    std::printf("%s{\"LocalPort\":%u,\"RemotePort\":%u,\"State\":%lu,\"Pid\":%lu,"
        "\"LocalScopeRaw\":%lu,\"RemoteScopeRaw\":%lu}", first ? "" : ",",
        static_cast<unsigned>(ntohs(static_cast<u_short>(port))),
        static_cast<unsigned>(ntohs(static_cast<u_short>(remotePort))), state, pid, scope, remoteScope);
    first = false;
}

int main(int argc, char** argv)
{
    if (argc != 3)
        return 2;
    const DWORD pid = std::strtoul(argv[1], nullptr, 10);
    const ULONG family = std::strtoul(argv[2], nullptr, 10) == 6 ? AF_INET6 : AF_INET;
    try
    {
        std::printf("{\"Layout\":{\"Tcp4\":%zu,\"Tcp6\":%zu,\"Udp4\":%zu,\"Udp6\":%zu,"
            "\"Tcp4StateOffset\":%zu,\"Tcp6StateOffset\":%zu,\"TableRowOffset\":%zu},\"Tcp\":[",
            sizeof(MIB_TCPROW_OWNER_PID), sizeof(MIB_TCP6ROW_OWNER_PID), sizeof(MIB_UDPROW_OWNER_PID),
            sizeof(MIB_UDP6ROW_OWNER_PID), offsetof(MIB_TCPROW_OWNER_PID, dwState),
            offsetof(MIB_TCP6ROW_OWNER_PID, dwState), offsetof(MIB_TCP6TABLE_OWNER_PID, table));
        auto tcp = read_table([&](void* data, DWORD* size) {
            return GetExtendedTcpTable(data, size, FALSE, family, TCP_TABLE_OWNER_PID_ALL, 0);
        });
        bool first = true;
        if (family == AF_INET)
        {
            const auto table = reinterpret_cast<const MIB_TCPTABLE_OWNER_PID*>(tcp.data());
            for (DWORD i = 0; i < table->dwNumEntries; ++i)
            {
                const auto& row = table->table[i];
                if (row.dwOwningPid == pid)
                    tcp_row(row.dwLocalPort, row.dwRemotePort, row.dwState, row.dwOwningPid, 0, 0, first);
            }
        }
        else
        {
            const auto table = reinterpret_cast<const MIB_TCP6TABLE_OWNER_PID*>(tcp.data());
            for (DWORD i = 0; i < table->dwNumEntries; ++i)
            {
                const auto& row = table->table[i];
                if (row.dwOwningPid == pid)
                    tcp_row(row.dwLocalPort, row.dwRemotePort, row.dwState, row.dwOwningPid,
                        row.dwLocalScopeId, row.dwRemoteScopeId, first);
            }
        }
        std::printf("],\"Udp\":[");
        auto udp = read_table([&](void* data, DWORD* size) {
            return GetExtendedUdpTable(data, size, FALSE, family, UDP_TABLE_OWNER_PID, 0);
        });
        first = true;
        auto print_udp = [&](DWORD port, DWORD owner, DWORD scope) {
            if (owner == pid)
            {
                std::printf("%s{\"LocalPort\":%u,\"Pid\":%lu,\"LocalScopeRaw\":%lu}",
                    first ? "" : ",", static_cast<unsigned>(ntohs(static_cast<u_short>(port))), owner, scope);
                first = false;
            }
        };
        if (family == AF_INET)
        {
            const auto table = reinterpret_cast<const MIB_UDPTABLE_OWNER_PID*>(udp.data());
            for (DWORD i = 0; i < table->dwNumEntries; ++i)
                print_udp(table->table[i].dwLocalPort, table->table[i].dwOwningPid, 0);
        }
        else
        {
            const auto table = reinterpret_cast<const MIB_UDP6TABLE_OWNER_PID*>(udp.data());
            for (DWORD i = 0; i < table->dwNumEntries; ++i)
                print_udp(table->table[i].dwLocalPort, table->table[i].dwOwningPid, table->table[i].dwLocalScopeId);
        }
        std::printf("],\"TcpTable2\":[");
        auto second = read_table([&](void* data, DWORD* size) {
            return family == AF_INET
                ? GetTcpTable2(static_cast<MIB_TCPTABLE2*>(data), size, FALSE)
                : GetTcp6Table2(static_cast<MIB_TCP6TABLE2*>(data), size, FALSE);
        });
        first = true;
        if (family == AF_INET)
        {
            const auto table = reinterpret_cast<const MIB_TCPTABLE2*>(second.data());
            for (DWORD i = 0; i < table->dwNumEntries; ++i)
            {
                const auto& row = table->table[i];
                if (row.dwOwningPid == pid)
                    tcp_row(row.dwLocalPort, row.dwRemotePort, row.dwState, row.dwOwningPid, 0, 0, first);
            }
        }
        else
        {
            const auto table = reinterpret_cast<const MIB_TCP6TABLE2*>(second.data());
            for (DWORD i = 0; i < table->dwNumEntries; ++i)
            {
                const auto& row = table->table[i];
                if (row.dwOwningPid == pid)
                    tcp_row(row.dwLocalPort, row.dwRemotePort, row.State, row.dwOwningPid,
                        row.dwLocalScopeId, row.dwRemoteScopeId, first);
            }
        }
        std::puts("]}");
        return 0;
    }
    catch (const std::exception& error)
    {
        std::fprintf(stderr, "%s\n", error.what());
        return 1;
    }
}
