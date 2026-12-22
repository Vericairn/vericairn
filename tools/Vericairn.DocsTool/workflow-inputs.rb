# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

require 'digest'
require 'json'

STDOUT.binmode # Preserve LF bytes on every platform, including the Windows text-mode default.
STDERR.set_encoding(Encoding::UTF_8)

# Load the build's retained parser and capture each workflow reference it observes.
root, commit, action_locations = ARGV
abort 'An exact lowercase build commit is required.' unless commit&.match?(/\A[0-9a-f]{40}(?:[0-9a-f]{24})?\z/)
# Dir.glob treats backslashes as escapes, including on Windows. Normalize before the checker and our own glob.
root = root.tr('\\', '/')
parser = '.github/scripts/check-workflow-actions.rb'
load File.join(root, parser)

uses = []
action_spans = []
directory = File.join(root, '.github/workflows')
allowed, errors = WorkflowActions.check(directory) do |file, line, action, scalar|
  path = ".github/workflows/#{file}"
  uses << { path: path, line: line, action: action }
  action_spans << [path, scalar] if action_locations
end
abort errors.join("\n") unless errors.empty?
allow_path = '.github/workflows/actions.allow'
if action_locations
  # The checker supplies each validated scalar's exact bounds. Record only its literal pin, in the same
  # UTF-16 character offsets the docs scanner uses. The sidecar is transient and the retained capture stays unchanged.
  locations = action_spans.group_by(&:first).flat_map do |path, spans|
    text = File.binread(File.join(root, path)).force_encoding(Encoding::UTF_8).delete_prefix("\uFEFF")
    lines = text.scan(/[^\r\n]*(?:\r\n|\r|\n|\z)/)
    spans.map do |_, value|
      next unless allowed.include?(value.value)
      scalar = lines[value.start_line..value.end_line]
      scalar[-1] = scalar[-1][0, value.end_column]
      scalar[0] = scalar[0][value.start_column..]
      scalar = scalar.join
      pin = value.value.rpartition('@').last
      at = scalar.rindex(pin)
      next unless at && scalar[(at + pin.length)..].match?(/\A['"]?[ \t\r\n]*\z/)
      before = lines.take(value.start_line).join + lines[value.start_line][0, value.start_column] + scalar[0, at]
      { path: path, action: value.value, offset: before.encode(Encoding::UTF_16LE).bytesize / 2 }
    end.compact
  end
  File.binwrite(action_locations, JSON.generate(locations))
end
paths = [parser, allow_path] + Dir.glob(File.join(directory, '*.{yml,yaml}')).map { |p| ".github/workflows/#{File.basename(p)}" }
sources = paths.sort.map do |path|
  full = File.join(root, path)
  abort 'A workflow input must be a regular file.' unless File.file?(full) && !File.symlink?(full)
  { path: path, hash: "sha256:#{Digest::SHA256.file(full).hexdigest}" }
end
puts JSON.pretty_generate({ format: 'vericairn.workflow-inputs/1', commit: commit, sources: sources,
                            allowed: allowed.sort, uses: uses.sort_by { |u| [u[:path], u[:line]] } })
