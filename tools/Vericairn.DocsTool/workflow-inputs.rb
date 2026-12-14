# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

require 'digest'
require 'json'

STDOUT.binmode # Preserve LF bytes on every platform, including the Windows text-mode default.
STDERR.set_encoding(Encoding::UTF_8)

# Load the build's retained parser and capture each workflow reference it observes.
root, commit = ARGV
abort 'An exact lowercase build commit is required.' unless commit&.match?(/\A[0-9a-f]{40}(?:[0-9a-f]{24})?\z/)
# Dir.glob treats backslashes as escapes, including on Windows. Normalize before the checker and our own glob.
root = root.tr('\\', '/')
parser = '.github/scripts/check-workflow-actions.rb'
load File.join(root, parser)

uses = []
directory = File.join(root, '.github/workflows')
errors = WorkflowActions.check(directory) do |file, line, action|
  uses << { path: ".github/workflows/#{file}", line: line, action: action }
end
abort errors.join("\n") unless errors.empty?
allow_path = '.github/workflows/actions.allow'
# The report lists each pin. GitHub entries also record owner and repository ids in the allow list.
allowed = File.readlines(File.join(root, allow_path)).map { |line| line.split('#', 2).first.to_s.strip.split(/\s+/).first }.compact
paths = [parser, allow_path] + Dir.glob(File.join(directory, '*.{yml,yaml}')).map { |p| ".github/workflows/#{File.basename(p)}" }
sources = paths.sort.map do |path|
  full = File.join(root, path)
  abort 'A workflow input must be a regular file.' unless File.file?(full) && !File.symlink?(full)
  { path: path, hash: "sha256:#{Digest::SHA256.file(full).hexdigest}" }
end
puts JSON.pretty_generate({ format: 'vericairn.workflow-inputs/1', commit: commit, sources: sources,
                            allowed: allowed.sort, uses: uses.sort_by { |u| [u[:path], u[:line]] } })
