// curl_stub.c - a stand-in libcurl.so.4 for msparser on Linux.
//
// Matrix Science's libmsparser.so.1 has a DT_NEEDED on libcurl.so.4 for its HTTP client
// (ms_http_client and friends: talking to a Mascot Server). BiblioSpec only reads local .dat
// files and never reaches that code, but the dynamic loader still has to satisfy the
// dependency, so a host without the system libcurl4 package could not load MascotShim at all.
// This library provides the 16 libcurl entry points msparser 3.2 imports (all unversioned
// symbols) and nothing else, so MascotShim loads anywhere glibc does. It is built next to
// libMascotShim.so, which carries a DT_RPATH of $ORIGIN; msparser has no RPATH/RUNPATH of its
// own, so its libcurl.so.4 lookup falls back to that and finds this file even when a real
// libcurl is installed.
//
// Behavior: global init/cleanup succeed; creating an easy or multi handle fails (NULL), so any
// msparser HTTP call fails cleanly with an error instead of doing network I/O. The slist
// functions are real, because a caller may build a header list before discovering it has no
// handle and will free it afterwards.
//
// The declarations below mirror libcurl's public ABI (curl/curl.h, curl/multi.h) without
// including them: every enum is int-sized and every handle is an opaque pointer.

#include <stdlib.h>
#include <string.h>

#define STUB_API __attribute__((visibility("default")))

typedef int CURLcode;   // CURLE_*
typedef int CURLMcode;  // CURLM_*
typedef int CURLoption;
typedef void CURL;
typedef void CURLM;
typedef struct CURLMsg CURLMsg;

#define CURLE_OK 0
#define CURLE_FAILED_INIT 2
#define CURLM_BAD_HANDLE 1

struct curl_slist
{
    char* data;
    struct curl_slist* next;
};

// Layout of curl_version_info_data up to age 0 (CURLVERSION_FIRST), then a zeroed tail so a
// caller that reads a later field without checking 'age' gets NULL/0 rather than garbage.
typedef struct
{
    int age;
    const char* version;
    unsigned int version_num;
    const char* host;
    int features;
    const char* ssl_version;
    long ssl_version_num;
    const char* libz_version;
    const char* const* protocols;
    void* reserved[32];
} curl_version_info_data;

static const char* const s_protocols[] = { NULL };

static const curl_version_info_data s_version_info =
{
    0,                          // age: CURLVERSION_FIRST
    "0.0.0-pwiz-mascotshim-stub",
    0,
    "x86_64-pc-linux-gnu",
    0,                          // no features
    NULL,
    0,
    NULL,
    s_protocols,
    { NULL },
};

STUB_API CURLcode curl_global_init(long flags)
{
    (void) flags;
    return CURLE_OK;
}

STUB_API void curl_global_cleanup(void)
{
}

STUB_API curl_version_info_data* curl_version_info(int type)
{
    (void) type;
    return (curl_version_info_data*) &s_version_info;
}

STUB_API const char* curl_easy_strerror(CURLcode code)
{
    (void) code;
    return "libcurl is not available: MascotShim provides a stub libcurl.so.4 (no network support)";
}

STUB_API CURL* curl_easy_init(void)
{
    return NULL;
}

STUB_API void curl_easy_cleanup(CURL* handle)
{
    (void) handle;
}

STUB_API CURLcode curl_easy_setopt(CURL* handle, CURLoption option, ...)
{
    (void) handle;
    (void) option;
    return CURLE_FAILED_INIT;
}

STUB_API CURLcode curl_easy_perform(CURL* handle)
{
    (void) handle;
    return CURLE_FAILED_INIT;
}

STUB_API CURLM* curl_multi_init(void)
{
    return NULL;
}

STUB_API CURLMcode curl_multi_cleanup(CURLM* multi)
{
    (void) multi;
    return CURLM_BAD_HANDLE;
}

STUB_API CURLMcode curl_multi_add_handle(CURLM* multi, CURL* handle)
{
    (void) multi;
    (void) handle;
    return CURLM_BAD_HANDLE;
}

STUB_API CURLMcode curl_multi_remove_handle(CURLM* multi, CURL* handle)
{
    (void) multi;
    (void) handle;
    return CURLM_BAD_HANDLE;
}

STUB_API CURLMcode curl_multi_perform(CURLM* multi, int* running_handles)
{
    (void) multi;
    if (running_handles)
        *running_handles = 0;
    return CURLM_BAD_HANDLE;
}

STUB_API CURLMsg* curl_multi_info_read(CURLM* multi, int* msgs_in_queue)
{
    (void) multi;
    if (msgs_in_queue)
        *msgs_in_queue = 0;
    return NULL;
}

STUB_API struct curl_slist* curl_slist_append(struct curl_slist* list, const char* data)
{
    struct curl_slist* node = (struct curl_slist*) malloc(sizeof(*node));
    if (!node)
        return NULL;
    node->data = data ? strdup(data) : NULL;
    if (data && !node->data)
    {
        free(node);
        return NULL;
    }
    node->next = NULL;
    if (!list)
        return node;
    struct curl_slist* last = list;
    while (last->next)
        last = last->next;
    last->next = node;
    return list;
}

STUB_API void curl_slist_free_all(struct curl_slist* list)
{
    while (list)
    {
        struct curl_slist* next = list->next;
        free(list->data);
        free(list);
        list = next;
    }
}
