#pragma once

#include <windows.h>
#include <filesystem>
#include <string>

namespace mecha_installer {

// The installer shares the bundled Python runtime with the assembler.
inline bool launch(const std::filesystem::path& tool_dir,
                   const std::filesystem::path& game_dir = {}, bool unattended = false,
                   bool manage = false) {
  const auto helper = tool_dir / L"arm_mustcode.dll";
  const wchar_t* mode = manage ? L"--manage-mecha" :
                        unattended ? L"--install-mecha-dir" : L"--install-mecha";
  std::wstring command = L"\"" + helper.wstring() + L"\" " + mode;
  if (!game_dir.empty()) command += L" \"" + (game_dir / L".").wstring() + L"\"";
  STARTUPINFOW startup{};
  startup.cb = sizeof(startup);
  PROCESS_INFORMATION process{};
  if (!CreateProcessW(helper.c_str(), command.data(), nullptr, nullptr, FALSE, 0,
                      nullptr, nullptr, &startup, &process)) return false;
  CloseHandle(process.hThread);
  DWORD status = 0;
  if (unattended &&
      (WaitForSingleObject(process.hProcess, INFINITE) != WAIT_OBJECT_0 ||
       !GetExitCodeProcess(process.hProcess, &status))) status = 1;
  CloseHandle(process.hProcess);
  return status == 0;
}

}  // namespace mecha_installer
