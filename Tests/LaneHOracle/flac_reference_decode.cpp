// Independent reconstructed-client libFLAC reference; not a production dependency.
// Exact retail libFLAC version is unknown. The original client write callback
// separately authenticates low-word extraction at 006ec198 / 006ec1aa.
#include <FLAC/stream_decoder.h>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <iostream>
#include <limits>

struct Output {
    FILE* file = nullptr;
    std::uint64_t frames = 0;
    unsigned channels = 0;
    unsigned rate = 0;
    bool error = false;
};

static FLAC__StreamDecoderWriteStatus write_frame(
    const FLAC__StreamDecoder*, const FLAC__Frame* frame,
    const FLAC__int32* const buffers[], void* data)
{
    auto& output = *static_cast<Output*>(data);
    if (frame->header.bits_per_sample != 16 || frame->header.channels == 0 ||
        (output.channels && output.channels != frame->header.channels) ||
        (output.rate && output.rate != frame->header.sample_rate) ||
        output.frames > std::numeric_limits<std::uint64_t>::max() - frame->header.blocksize) {
        output.error = true;
        return FLAC__STREAM_DECODER_WRITE_STATUS_ABORT;
    }
    output.channels = frame->header.channels;
    output.rate = frame->header.sample_rate;
    for (unsigned i = 0; i < frame->header.blocksize; ++i) {
        for (unsigned c = 0; c < output.channels; ++c) {
            // This is the original callback's low WORD store, not normalized s32.
            const std::uint16_t value = static_cast<std::uint16_t>(buffers[c][i]);
            const unsigned char bytes[2] = {
                static_cast<unsigned char>(value),
                static_cast<unsigned char>(value >> 8)
            };
            if (std::fwrite(bytes, 1, 2, output.file) != 2) {
                output.error = true;
                return FLAC__STREAM_DECODER_WRITE_STATUS_ABORT;
            }
        }
    }
    output.frames += frame->header.blocksize;
    return FLAC__STREAM_DECODER_WRITE_STATUS_CONTINUE;
}

static void decoder_error(const FLAC__StreamDecoder*, FLAC__StreamDecoderErrorStatus, void* data)
{
    static_cast<Output*>(data)->error = true;
}

int main(int argc, char** argv)
{
    if (argc != 3) {
        std::cerr << "usage: flac_reference_decode INPUT.flac OUTPUT.s16le\n";
        return 2;
    }
    Output output;
    output.file = std::fopen(argv[2], "wb");
    if (!output.file) return 3;
    auto* decoder = FLAC__stream_decoder_new();
    if (!decoder) { std::fclose(output.file); return 4; }
    const auto initialized = FLAC__stream_decoder_init_file(
        decoder, argv[1], write_frame, nullptr, decoder_error, &output);
    const bool complete = initialized == FLAC__STREAM_DECODER_INIT_STATUS_OK &&
        FLAC__stream_decoder_process_until_end_of_stream(decoder) &&
        FLAC__stream_decoder_get_state(decoder) == FLAC__STREAM_DECODER_END_OF_STREAM;
    const bool finished = FLAC__stream_decoder_finish(decoder);
    FLAC__stream_decoder_delete(decoder);
    const bool closed = std::fclose(output.file) == 0;
    if (!complete || !finished || output.error || !closed || !output.frames) return 5;
    std::cout << "frames=" << output.frames << " channels=" << output.channels
              << " rate=" << output.rate << " bits=16\n";
    return 0;
}
