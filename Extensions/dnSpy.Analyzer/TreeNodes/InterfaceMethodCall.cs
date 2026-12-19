using System.Collections.Generic;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnSpy.Contracts.Decompiler;

namespace dnSpy.Analyzer.TreeNodes {
	readonly struct InterfaceMethodCall {
		readonly ITypeDefOrRef interfaceType;
		public MethodDef Method { get; }

		InterfaceMethodCall(MethodDef method, ITypeDefOrRef interfaceType) {
			Method = method;
			this.interfaceType = interfaceType;
		}

		public static IEnumerable<InterfaceMethodCall> FindSlots(MethodDef implementation) {
			if (implementation.IsStatic || !implementation.IsVirtual || implementation.DeclaringType.IsInterface)
				yield break;

			foreach (var slot in FindDeclaredSlots(implementation))
				yield return slot;

			if (implementation.IsNewSlot)
				yield break;

			var baseMethods = new Queue<MethodDef>(TypesHierarchyHelpers.FindBaseMethods(implementation, compareReturnType: false));
			if (baseMethods.Count == 0)
				yield break;

			var redeclaredInterfaces = new HashSet<ITypeDefOrRef>(TypeEqualityComparer.Instance);
			foreach (var type in TypesHierarchyHelpers.GetTypeAndBaseTypes(implementation.DeclaringType)) {
				if (type.Resolve() is not TypeDef definition)
					continue;
				var arguments = (type as GenericInstSig)?.GenericArguments;
				if (baseMethods.Count != 0 && baseMethods.Peek().DeclaringType == definition) {
					var baseMethod = baseMethods.Dequeue();
					if (!baseMethod.IsVirtual)
						yield break;
					foreach (var slot in FindDeclaredSlots(baseMethod)) {
						var iface = ResolveInterface(slot.interfaceType, arguments);
						if (iface is not null && !redeclaredInterfaces.Contains(iface))
							yield return new InterfaceMethodCall(slot.Method, iface);
					}
					if (baseMethod.IsNewSlot)
						yield break;
				}
				foreach (var iface in GetInterfaces(definition, arguments))
					redeclaredInterfaces.Add(iface);
			}
		}

		static IEnumerable<InterfaceMethodCall> FindDeclaredSlots(MethodDef implementation) {
			foreach (var @override in implementation.Overrides) {
				var declaration = @override.MethodDeclaration;
				if (declaration.ResolveMethodDef() is MethodDef slot && slot.DeclaringType.IsInterface)
					yield return new InterfaceMethodCall(slot, declaration.DeclaringType);
			}

			if (!implementation.IsPublic)
				yield break;
			var declaringType = implementation.DeclaringType;
			foreach (var iface in GetInterfaces(declaringType)) {
				var definition = iface.ResolveTypeDef();
				if (definition is null)
					continue;
				foreach (var slot in definition.Methods) {
					if (slot.IsStatic || !slot.IsVirtual || !TypesHierarchyHelpers.MatchInterfaceMethod(implementation, slot, iface))
						continue;
					// An explicit implementation takes precedence over a public method with the same signature.
					if (!HasExplicitImplementation(declaringType, slot, iface))
						yield return new InterfaceMethodCall(slot, iface);
				}
			}
		}

		static bool HasExplicitImplementation(TypeDef type, MethodDef slot, ITypeDefOrRef iface) {
			foreach (var method in type.Methods) {
				foreach (var @override in method.Overrides) {
					var declaration = @override.MethodDeclaration;
					if (declaration.Name == slot.Name && Helpers.CheckEquals(declaration.ResolveMethodDef(), slot) &&
						new SigComparer().Equals(declaration.DeclaringType, iface))
						return true;
				}
			}
			return false;
		}

		static ITypeDefOrRef? ResolveInterface(ITypeDefOrRef type, IList<TypeSig>? arguments) =>
			GenericArgumentResolver.Resolve(type.ToTypeSig(), arguments, null)?.ToTypeDefOrRef();

		static IEnumerable<ITypeDefOrRef> GetInterfaces(TypeDef type, IList<TypeSig>? typeArguments = null) {
			var visited = new HashSet<ITypeDefOrRef>(TypeEqualityComparer.Instance);
			var pending = new Stack<ITypeDefOrRef>();
			foreach (var impl in type.Interfaces) {
				var iface = ResolveInterface(impl.Interface, typeArguments);
				if (iface is not null)
					pending.Push(iface);
			}
			while (pending.Count != 0) {
				var iface = pending.Pop();
				if (!visited.Add(iface))
					continue;
				yield return iface;
				if (iface.ResolveTypeDef() is not TypeDef definition)
					continue;
				var arguments = iface.TryGetGenericInstSig()?.GenericArguments;
				foreach (var impl in definition.Interfaces) {
					var inherited = ResolveInterface(impl.Interface, arguments);
					if (inherited is not null)
						pending.Push(inherited);
				}
			}
		}

		public bool Matches(Instruction instruction) {
			if (instruction.OpCode.Code != Code.Callvirt && instruction.OpCode.Code != Code.Ldvirtftn)
				return false;
			return instruction.Operand is IMethod operand && operand.Name == Method.Name &&
				new SigComparer().Equals(operand.DeclaringType, interfaceType) &&
				new SigComparer().Equals(operand.MethodSig, Method.MethodSig);
		}
	}
}
