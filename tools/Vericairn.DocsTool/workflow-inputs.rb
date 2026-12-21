# SPDX-License-Identifier: Apache-2.0
# Copyright (c) 2026 Jason Furr

require 'digest'
require 'json'

STDOUT.binmode # Preserve LF bytes on every platform, including the Windows text-mode default.
STDERR.set_encoding(Encoding::UTF_8)

# Build adapter, not a second policy checker. Load FIX-13 unchanged and observe the visits it performs.
root, commit, action_locations = ARGV
abort 'An exact lowercase build commit is required.' unless commit&.match?(/\A[0-9a-f]{40}(?:[0-9a-f]{24})?\z/)
# Dir.glob treats backslashes as escapes, including on Windows. Normalize before the checker and our own glob.
root = root.tr('\\', '/')
parser = '.github/scripts/check-workflow-actions.rb'
load File.join(root, parser)

module CaptureWorkflowUses
  attr_accessor :uses, :action_spans

  # The checker's own further arguments pass through unchanged.
  def visit(node, file, allowed, errors, *rest)
    if node.is_a?(Psych::Nodes::Mapping)
      node.children.each_slice(2) do |key, value|
        next unless key.is_a?(Psych::Nodes::Scalar) && key.value == 'uses'
        next unless value.is_a?(Psych::Nodes::Scalar)
        path = ".github/workflows/#{file}"
        uses << { path: path, line: key.start_line + 1, action: value.value }
        action_spans << [path, value] if allowed.include?(value.value)
      end
    end
    super
  end
end
WorkflowActions.singleton_class.prepend(CaptureWorkflowUses)
WorkflowActions.uses = []
WorkflowActions.action_spans = []
directory = File.join(root, '.github/workflows')
errors = WorkflowActions.check(directory)
abort errors.join("\n") unless errors.empty?
allow_path = '.github/workflows/actions.allow'
# From CI-08 an entry records its owner and repository ids after the action; the report lists the actions at their commits.
allowed = File.readlines(File.join(root, allow_path)).map { |line| line.split('#', 2).first.to_s.strip.split(/\s+/).first }.compact
if action_locations
  # The checker supplies each validated scalar's exact bounds. Record only its literal pin, in the same
  # UTF-16 character offsets the docs scanner uses. The sidecar is transient and the retained capture stays unchanged.
  locations = WorkflowActions.action_spans.group_by(&:first).flat_map do |path, spans|
    text = File.binread(File.join(root, path)).force_encoding(Encoding::UTF_8).delete_prefix("\uFEFF")
    lines = text.scan(/[^\r\n]*(?:\r\n|\r|\n|\z)/)
    spans.map do |_, value|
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
                            allowed: allowed.sort, uses: WorkflowActions.uses.sort_by { |u| [u[:path], u[:line]] } })
