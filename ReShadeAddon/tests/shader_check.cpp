#include "effect_parser.hpp"
#include "effect_codegen.hpp"
#include "effect_preprocessor.hpp"
#include <cstdlib>
#include <iostream>
#include <memory>
// Usage: shader_check <effect file> <expected entry point count>
int main(int argc, char **argv) {
    if (argc != 3) return 2;
    const size_t expected = std::strtoul(argv[2], nullptr, 10);
    reshadefx::preprocessor pp;
    pp.add_macro_definition("BUFFER_WIDTH", "3840");
    pp.add_macro_definition("BUFFER_HEIGHT", "2160");
    if (!pp.append_file(argv[1])) { std::cerr << pp.errors(); return 1; }
    std::unique_ptr<reshadefx::codegen> codegen(reshadefx::create_codegen_dxbc(50, false, false, 3));
    reshadefx::parser parser;
    if (!parser.parse(pp.output(), codegen.get())) { std::cerr << parser.errors(); return 1; }
    std::cerr << pp.errors() << parser.errors(); // warnings, if any
    for (const auto &entry : codegen->module().entry_points) {
        std::string code, assembly, errors;
        if (!codegen->assemble_code_for_entry_point(entry.first, code, assembly, errors)) {
            std::cerr << errors; return 1;
        }
        std::cout << entry.first << ": " << code.size() << " bytes DXBC\n";
    }
    const size_t found = codegen->module().entry_points.size();
    if (found != expected) {
        std::cerr << "Expected " << expected << " entry points, found " << found << "\n";
        return 1;
    }
    return 0;
}
